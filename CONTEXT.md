# Domain glossary

## Backend

An HAProxy destination pool that owns one or more servers and the policy used to distribute traffic between them.

## Backend reference

A frontend relationship that targets a backend, either as its default backend or through a conditional backend-switching rule.

## Configuration draft

The complete HAProxy configuration currently being edited locally but not yet saved.

## Saved baseline

The latest HAProxy configuration loaded from or successfully saved to the managed instance. Discarding a configuration draft restores this state.

## Runtime status

Operational telemetry for backends and servers. Refreshing runtime status does not change the configuration draft.

## Server

One concrete traffic destination owned by a backend.

## Cluster

One highly available HAProxy pair behind a VIP, such as `spu` (internal) or `pub` (public edge). The editor manages one cluster at a time; exposures belong to the cluster they were created on.

## Primary

The cluster member the editor writes to, through its own Data Plane API (never through the VIP). It is the source of truth for the cluster's configuration.

## Replica

A cluster member the editor only reads. An external sync process copies the primary's configuration onto it; the editor reports whether that copy matches.

## VIP holder

The cluster member currently answering on the cluster's virtual IP, so the one receiving traffic.