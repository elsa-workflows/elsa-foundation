# Elsa Foundation

`elsa-foundation` is the .NET 10 workflow engine "Elsa 4": an engine (`engine/`) and modules (`modules/`) that a host
(`hosts/`) composes into a running server. Term definitions are authoritative in [`docs/glossary/elsa.md`](docs/glossary/elsa.md)
(Elsa terms) and [`docs/glossary/root.md`](docs/glossary/root.md) (framework terms); this file only orients.

## Entry point

The process starts in [`hosts/src/Elsa.Workbench.Host/Program.cs`](hosts/src/Elsa.Workbench.Host/Program.cs). It builds one
or more CShells shells from [`hosts/src/Elsa.Workbench.Host/shells.json`](hosts/src/Elsa.Workbench.Host/shells.json); every
key under `CShells:Shells:default:Features` names an `IShellFeature` class that registers services. A library
whose feature is not listed there is not running. [How a workflow executes](docs/how-a-workflow-executes.md)
traces one request from `Program.cs` to a durable checkpoint.

## The three planes

- **Design** (`modules/Workflows/src/Design`, `modules/Activities/src/Design`): authoring. Definitions, drafts and
  immutable versions, plus the activity catalog and validations. Nothing here runs a workflow.
- **Publishing** (`modules/Workflows/src/Publishing`): compiles a definition version into a content-addressed
  `WorkflowExecutable` and saves it through `IWorkflowExecutableStore`. This is the only bridge from Design to Runtime.
- **Runtime** executes published workflows. The [engine](engine/README.md) keeps every run as a durable actor, with its own
  messages, jobs and commits, and holds the [rules of a workflow turn](engine/src/Model/README.md). Runtime contracts live
  in [Core](engine/src/Runtime/Core). [Runtime.Hosting](modules/Workflows/src/Runtime/Hosting) connects the engine to a web
  shell, and [Runtime.Api](modules/Workflows/src/Runtime/Api/Elsa.Workflows.Runtime.Api) serves
  execution and inspection. Runtime must not depend on Design.

Activity implementations (`HttpEndpoint`, `Sequence`, `Flowchart`, ...) live under `modules/Activities/src/<Name>`
or in the module they belong to.

## Persistence

`WorkflowsRuntimeKernelHosting` selects the built-in Actor store for the shell. Stock Workbench uses a dedicated
SQLite file for Actor execution. The Workbench Compose profile uses a separate PostgreSQL database for Actor
execution. Other durable stores use their module's EF Core feature and control-plane connection, which defaults
to `ConnectionStrings:Elsa` in Workbench. [ADR 0073](docs/adr/0073-ef-core-is-the-only-first-party-persistence-family.md)
describes the first-party persistence family.

Decisions are recorded in [`docs/adr/`](docs/adr/README.md).
