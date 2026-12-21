# API

This folder contains the backend side of HAProxy Editor.

The backend is built on ASP.NET Core and is responsible for:

- exposing authenticated endpoints,
- reading and writing HAProxy configuration through the Data Plane API,
- validating configuration changes,
- and producing dashboard-oriented snapshots for the frontend.

## Project layout

```text
Haproxy.Editor.Api/
├─ Haproxy.Editor.Abstractions/      # Shared contracts and snapshot models
├─ Haproxy.Editor.Adapters.Docker/   # Docker-oriented adapters
├─ Haproxy.Editor.Adapters.Haproxy/  # HAProxy Data Plane integration
├─ Haproxy.Editor.Core/              # Business logic
├─ Haproxy.Editor.Core.Tests/        # Core/backend tests
├─ Haproxy.Editor.WebApi/            # ASP.NET Core host
├─ Haproxy.Editor.WebApi.Tests/      # API-level tests
└─ nuget.config
```

## Architecture

### `Haproxy.Editor.Abstractions`

Defines the shared types used between layers, especially:

- configuration models,
- resource snapshots,
- and other cross-layer contracts.

### `Haproxy.Editor.Core`

Contains the main business logic.

The central orchestration point is `HaproxyService`, which translates HAProxy resources into application-friendly snapshot models and applies configuration mutations using transaction-based flows.

### `Haproxy.Editor.Adapters.Haproxy`

Contains the integration with the HAProxy Data Plane API.

This layer should remain the place where low-level HAProxy API concerns are handled.

### `Haproxy.Editor.WebApi`

Hosts the HTTP API.

Responsibilities include:

- authentication and authorization,
- Swagger / OpenAPI,
- CORS,
- endpoint mapping,
- module registration and host composition.

## Endpoint surface

The Web API exposes authenticated `/haproxy` endpoints for:

- config read,
- config write,
- config validation,
- dashboard snapshot read.

## Config workflow

Backend writes follow a transaction pattern against HAProxy:

- **validate**: create transaction, apply changes, discard transaction
- **save**: create transaction, apply changes, commit transaction

This behavior is important for keeping edits safe and predictable.

## Configuration

Key runtime configuration lives in:

`Haproxy.Editor.WebApi/appsettings.json`

Important sections include:

- `App:Clusters` (or the legacy single-instance `App:DataPlaneApi`)
- `Oidc`
- `OpenTelemetry`

`App:Clusters` declares each HAProxy pair. The first one is the default. Exactly one instance per cluster is `Primary`: the editor writes there only, so point it at the node itself, never at the VIP, or a failover would send writes to the replica. Replicas are read-only and need their own Data Plane API to report sync state. `VipUrl` (optional) is the Data Plane API reached through the VIP; it tells which node holds it.

```json
"App": {
	"Clusters": [
		{
			"Id": "spu",
			"Name": "Internal",
			"Username": "admin",
			"Password": "<secret>",
			"VipUrl": "https://proxy.elylan:5555/v3",
			"Instances": [
				{ "Name": "ely-proxy-01", "Role": "Primary", "BaseUrl": "https://ely-proxy-01.elylan:5555/v3" },
				{ "Name": "ely-proxy-02", "Role": "Replica", "BaseUrl": "https://ely-proxy-02.elylan:5555/v3" }
			]
		},
		{
			"Id": "pub",
			"Name": "Public edge",
			"Username": "admin",
			"Password": "<secret>",
			"VipUrl": "https://10.0.30.10:5555/v3",
			"Instances": [
				{ "Name": "ely-edge-01", "Role": "Primary", "BaseUrl": "https://ely-edge-01.elylan:5555/v3" },
				{ "Name": "ely-edge-02", "Role": "Replica", "BaseUrl": "https://ely-edge-02.elylan:5555/v3" }
			]
		}
	]
}
```

Instance names should match the hostnames the Data Plane API reports, so the VIP holder is recognized. Adding a cluster or an instance needs an API restart. Exposures created before clusters existed belong to the first cluster.

Use environment-specific overrides for real deployments rather than relying only on committed defaults.

## Commands

From the repository root:

### Build

```powershell
dotnet build .\Haproxy.Editor.slnx
```

### Run tests

```powershell
dotnet test --solution .\Haproxy.Editor.slnx
```

### Run one backend test

```powershell
dotnet test --project .\Haproxy.Editor.Api\Haproxy.Editor.Core.Tests\Haproxy.Editor.Core.Tests.csproj --filter-method "*HaproxyServiceTests.SaveConfig_commits_transaction_after_resource_creation"
```

## Conventions

- Prefer extending the existing module structure rather than wiring services ad hoc.
- Treat abstractions as the shared contract between backend and frontend.
- Keep transaction-based write behavior consistent across new save/validate flows.
- Do not hand-edit generated HAProxy client code.
