# AGENTS instructions for `haproxy-virtualizer`

This file is for Codex-style agents working in this repository. Prefer non-destructive investigation. Starting and stopping the Aspire stack is allowed and expected when a change needs runtime verification.

## Build, test, and lint commands

### Backend (`Haproxy.Editor.Api`)

- The .NET SDK is pinned in the root `global.json` to `11.0.100` (`latestFeature` roll-forward).
- Build the .NET projects from the repo root with:
  - `dotnet build .\Haproxy.Editor.slnx`
- Run all backend tests with:
  - `dotnet test --solution .\Haproxy.Editor.slnx`
- Run a single backend test with:
  - `dotnet test --project .\Haproxy.Editor.Api\Haproxy.Editor.Core.Tests\Haproxy.Editor.Core.Tests.csproj --filter-method "*HaproxyServiceTests.SaveConfig_commits_transaction_after_resource_creation"`
- Backend tests use xunit.v3 on Microsoft.Testing.Platform (enabled through `test.runner` in `global.json`), Shouldly assertions and Testcontainers for Docker-backed integration tests. Pass `TestContext.Current.CancellationToken` to cancellable calls in tests.
- There is no dedicated backend lint command checked into this repository.

### Frontend (`Haproxy.Editor.Front`)

- Use `pnpm` 12 and Node.js 26+; the repo includes `pnpm-lock.yaml` and the Aspire AppHost config uses `.WithPnpm()`.
- The toolchain is Vite+ (`vp`): Oxlint and Oxfmt replace ESLint and Prettier, and Vitest is imported from `vite-plus/test`.
- Run formatting, lint and type checks with:
  - `pnpm check`
- Run frontend lint with:
  - `pnpm lint`
- Format the frontend with:
  - `pnpm fmt`
- Run all frontend tests with:
  - `pnpm test -- --run`
- Run a single frontend test file with:
  - `pnpm test -- --run tests/units/config.reducer.test.ts`
- Build the frontend with:
  - `pnpm build`
- Never hand-edit `Haproxy.Editor.Front\src\core\apis\generated\*`.
- Refresh the generated frontend API client from the backend Swagger endpoint with:
  - `pnpm refresh:api`
- Before running `pnpm refresh:api`, ask the user to rebuild or restart the backend so the Swagger document is current.

### End-to-end tests (`Haproxy.Editor.Front`)

- The Playwright suite boots the real Aspire stack (MongoDB, Keycloak, HAProxy, the API and the Vite frontend). Docker must be running.
- Run it from `Haproxy.Editor.Front` with:
  - `pnpm test:e2e`
- The suite is intentionally separate from `dotnet test --solution .\Haproxy.Editor.slnx` because container startup makes it much slower than the unit and integration suites.
- `Haproxy.Editor.AppHost\haproxy` holds a real production configuration. Playwright copies it to a temporary directory and re-points the container bind mount there, so a test run never edits the tracked `haproxy.cfg`. Keep that behaviour when adding tests.
- The Data Plane API credentials in that folder (`haproxy.cfg`, `haproxy.cfg.lkg`, `dataplaneapi.yml`) and in `Haproxy.Editor.WebApi/appsettings.json` are a local-dev placeholder. When refreshing the folder from production, never copy the production `userlist` password: this repository is public.

### Local orchestration

- Aspire may be started and stopped freely for verification: `aspire run` from the repo root, or by running `Haproxy.Editor.AppHost`.
- Before starting a stack, check whether one is already running, and prefer reusing it over starting a duplicate.
- Stop what you started once the verification is done.

## High-level architecture

- `Haproxy.Editor.AppHost` is the top-level orchestrator. It starts:
  - an HAProxy container mounted from `Haproxy.Editor.AppHost\haproxy`
  - the ASP.NET Core API project
  - the Vite frontend app
- Startup order is intentional: the API waits for the HAProxy container, and the frontend waits for the API.

- `Haproxy.Editor.Api` is split into layers:
  - `Haproxy.Editor.Abstractions`: shared contracts, config objects, and snapshot models
  - `Haproxy.Editor.Core`: business logic, especially `HaproxyService`
  - `Haproxy.Editor.Adapters.Haproxy`: the HAProxy Data Plane integration and generated client
  - `Haproxy.Editor.WebApi`: minimal API host, auth, Swagger, CORS, and endpoint mapping

- Backend composition is module-based rather than wiring everything directly in `Program.cs`.
  - `Program.cs` calls `builder.AddModule<...>()`
  - each `*Module.cs` registers a slice of the application
  - `CoreModule` and adapter modules use assembly scanning to register services/adapters

- The API surface is intentionally narrow. Controllers under `Haproxy.Editor.WebApi\Controllers` expose:
  - `/config`: config read, write and validation (authenticated)
  - `/dashboard`: dashboard snapshot read (authenticated)
  - `/exposures` and `/schema` (authenticated), plus the MCP server on `/mcp`
  - `/metrics`: anonymous Prometheus target serving `haproxy_editor_backend_route_info`, which maps each backend to the frontends routing to it. It is hidden from Swagger. Grafana's "HAProxy — Traffic" dashboard joins it on `proxy` with the HAProxy exporter's `haproxy_backend_*` series.

- `HaproxyService` is the main backend orchestrator. It translates HAProxy Data Plane resources into shared snapshot models and uses transaction-based writes for save/validate flows.

- Several HAProxy clusters (`App:Clusters`, see `CONTEXT.md`) are managed by one API.
  - every request targets one cluster through `IClusterContext`, an `AsyncLocal` selected by the `X-Haproxy-Cluster` header (`ClusterSelectionMiddleware`), the MCP tools' `cluster` argument, or the stored `ClusterId` of an exposure; no selection means the first declared cluster
  - writes go only to the cluster's single `Primary` instance through `IHaproxyClientProvider.Primary`; replicas are read-only and only probed by `ClusterService` (Data Plane `info` plus a SHA-256 of the raw configuration, ignoring the `_version`/`_md5hash` header) and the optional `VipUrl` names the VIP holder
  - caches keyed per cluster must include `IClusterContext.Current.Id`
  - the legacy `App:DataPlaneApi` block still works and becomes the single cluster `default`
  - named HTTP clients are registered per declared instance at startup, so adding a cluster or an instance needs an API restart
  - the frontend keeps the selection in `src\view\context\cluster.context.tsx` (localStorage plus a `?cluster=` link) and sends the header through `clusterRequest`; query keys carry the cluster, and the configuration draft remounts when it changes

- The API runs as several instances behind a load balancer without affinity. `TwoInstanceTests` starts two of them on a real Data Plane API and MongoDB.
  - configuration writes have no lock: the Data Plane API refuses a stale version, and `HaproxyService` turns every form of that refusal into `ResourceConflictException` (HTTP 409)
  - known limit: a raw push with `skip_version=true` and no `_version` header makes the configuration version go backwards, so a very old draft could match the version again and be accepted
  - exposure mutations also write MongoDB, so they take the single `MongoExposureMutationLock` lease (45 s, MongoDB server clock). A deletion records `DeletionStarted` before it changes HAProxy, so that a retry after a crash can finish it
  - the MongoDB client has a 10 s socket timeout (`socketTimeoutMS` in the connection string wins): without it, requests hang when the primary vanishes without closing its connections
  - semaphores held during a Data Plane API call are per cluster: one hanging HAProxy must not block the others
  - in-memory caches are per instance: keep them short, and check the configuration version when stale data would be wrong
  - the MCP transport is stateless: a tool cannot rely on a session

- `Haproxy.Editor.Front` is a React + TanStack Query + Inversify app. There is no Redux.
  - React Router is assembled in `src\view\App.tsx`
  - server state goes through TanStack Query hooks in `src\core\api\queries.ts` and `mutations.ts`
  - shared client state lives in React contexts under `src\view\context` (configuration draft, auth, theme, workspace navigation)
  - DI is assembled in `src\core\di`
  - API-facing services live in `src\core\services`

- `src\store\modules\config` and `dashboard` hold only types and pure mapping utils, not a store.

- Runtime frontend config is read from `window["haproxy-editor"]`.
  - `config.endpoints.apiUrl` is used by `src\core\apis\api.ts`
  - `config.endpoints.grafanaUrl` feeds the Grafana links in `src\core\services\grafana.utils.ts`; leave it empty to hide them
  - the router is also attached to the same window namespace for navigation outside components

## Key conventions

- Prefer extending existing module registration instead of manual one-off DI wiring.
  - Backend additions should usually go into an existing `*Module.cs`
  - frontend services/apis should be bound in `src\core\di\api.di.ts` or `services.di.ts`

- Treat the shared snapshot types as the contract between layers.
  - backend models under `Haproxy.Editor.Abstractions\Data`
  - frontend state/types mirror those shapes in `src\store\modules\config` and `dashboard`

- Backend writes and validations follow a transaction pattern against the HAProxy Data Plane API.
  - validate starts a transaction, applies changes, and deletes the transaction
  - save starts a transaction, applies changes, and commits it
  - keep new write flows consistent with that pattern

- Frontend data fetching goes through the query and mutation hooks.
  - add a hook to `src\core\api\queries.ts` or `mutations.ts`, with its key in `qk`
  - resolve services inside the hook with `container.get(ServiceClass)`
  - keep side effects in hooks and service classes, not inside React components

- Keep generated clients as generated code.
  - do not hand-edit `Haproxy.Editor.Api\Haproxy.Editor.Adapters.Haproxy\Connected Services\Haproxy\HaproxyClient.cs`
  - do not hand-edit `Haproxy.Editor.Front\src\core\apis\generated\*`
  - if the frontend API surface changes, ask the user to rebuild or restart the backend first, then regenerate it with `pnpm refresh:api`

- Frontend routing is centralized in `src\config\view.config.ts`. Add or change routes there rather than scattering hard-coded paths through components.

- The Vite dev server proxies `/api` to `https://localhost:7252` and strips the `/api` prefix. Keep that in mind when debugging frontend-to-API traffic locally.

## Commit messages

Subject line only — no body, and no trailers (in particular, never add `Co-Authored-By`).

```text
<Scope> -- <Imperative summary>
```

`<Scope>` is `Backend`, `Front`, or `All` when the change spans both.

```text
All -- Harden configuration workflows and dashboard performance
Front -- Redesign HAProxy management and exposure workflows
Backend -- Refactor HAProxy preview UI with line numbers, syntax highlighting, and balance algorithm dropdown
```

Merged pull requests keep their ` (#N)` suffix; commits made directly on a branch have none.

## Codex-specific working style

- Verify behaviour changes against a running stack rather than reasoning about them. Start Aspire when needed and stop it afterwards.
- Before regenerating frontend API clients, stop and ask the user to rebuild or restart the backend; only then run `pnpm refresh:api`.
