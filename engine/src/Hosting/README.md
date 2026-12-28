# Elsa.Workflows.Engine.Hosting

Runs the workflow engine in a host. Select the feature `WorkflowsEngineHosting` in the default shell of a host
that has no web API for runs. It starts the owner of the runs, restores what was published, and runs background jobs. Code in the
same process starts a workflow with the shell's `IWorkflowStartDispatcher`.

The engine binds its tenant with `EmbeddedActorTenant.Bind` of [the embedded actor host](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Hosting/README.md),
so the engine and the actor host use the same configured tenant. `EmbeddedActorTenant.Isolate` derives the isolated scope for a purpose.

The feature needs the stores of the Runtime module for executables and publications, and a store for the engine itself: a SQLite
file, or a PostgreSQL, SQL Server or MySQL database. It prepares the engine's tables, starts the owner after the publications are loaded, and stops it
before the shell goes away.

For a host with a web API, use the feature `WorkflowsRuntimeHosting` of
[`Elsa.Workflows.Runtime.Hosting`](https://github.com/elsa-workflows/elsa-foundation/blob/main/modules/Workflows/src/Runtime/Hosting/README.md),
which adds the HTTP API and workflows that start from an HTTP request.

An app that only wants to run workflows does not select a feature. It calls `AddElsa` from the
[`Elsa.Hosting` package](https://github.com/elsa-workflows/elsa-foundation/tree/main/hosts/src/Hosting/Elsa.Hosting).
