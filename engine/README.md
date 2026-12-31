# The workflow engine

The engine runs published workflows. It keeps every run as one durable actor: messages come into its inbox, a turn handles
them, and one database commit saves the new state, the timers, the jobs and the messages to others.

| Project | What it does |
|---|---|
| `Elsa.Activities.Core` | What an activity is written against |
| `Elsa.Workflows.Runtime.Core` | What the modules may use of the engine: executables, runs and their inspection |
| [`Elsa.Actors.Core`](../foundation/Actors/src/Core/README.md) | Actor identity, `BoundScope`, ingress, messages, turns, jobs, recovery, reads and retention contracts |
| [`Elsa.Actors`](../foundation/Actors/src/Actors/README.md) | Built-in workers, inboxes, commits, timers, jobs, journal, node lifetime and partition ownership |
| [`Elsa.Actors.Hosting`](../foundation/Actors/src/Hosting/README.md) | Binds the configured tenant for an embedded actor host |
| [`Elsa.Actors.Persistence.EntityFrameworkCore`](../foundation/Actors/src/Persistence/EntityFrameworkCore/README.md) | Actor delivery, reads and ownership-checked writes in the shared store |
| [`Elsa.Actors.Persistence.Schema.EntityFrameworkCore`](../foundation/Actors/src/Persistence/Schema/EntityFrameworkCore/README.md) | Actor mappings for the shared EF model |
| `Elsa.Workflows.Engine.Core` | Execution model contracts, workflow operations, playback, recorded values and named outputs |
| `Elsa.Workflows.Engine` | Store selection, workflow starts, events, schedules and workflow reads, independent of the database |
| `Elsa.Workflows.Engine.Model` | The rules of a workflow turn, without I/O |
| `Elsa.Workflows.Runtime.Graph` | The rules of a flowchart, which the model uses |
| `Elsa.Workflows.Engine.Persistence.EntityFrameworkCore` | Workflow admission, projections, reads and cleanup in the shared store |
| `Elsa.Workflows.Engine.Persistence.Server` | Starts the nodes of a host on a database server: PostgreSQL, SQL Server or MySQL |
| `Elsa.Workflows.Engine.Persistence.Sqlite` | The same on a SQLite file |
| `Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore` | The combined actor and workflow model and its migrations, as the EF module `Engine` |
| `Elsa.Workflows.Engine.Serving` | Turns a published executable into a workflow of the model, and holds what a host serves |
| `Elsa.Workflows.Engine.Hosting` | The shell feature that runs the engine in a host |

The HTTP API of runs and the feature for web hosts are in the Workflows module: `Elsa.Workflows.Runtime.Api` and
`Elsa.Workflows.Runtime.Hosting`.

A host starts the engine with one of the two features. A program that brings its own execution model
can register its actor type and start a node against the installed engine store.

`IIngress` takes a `BoundScope` from the trusted host. Both types live in `Elsa.Actors.Core`.
In production, `EmbeddedActorTenant` in `Elsa.Actors.Hosting` issues the scope. The workflow engine
binds through it too, so both hosts share one configured tenant.

A host applies the migrations in its Prepare phase. Table changes follow the
[4.0 schema policy](../tools/ef/README.md#schema-changes-for-40).

Read more:

- [How a workflow executes](../docs/how-a-workflow-executes.md)
- [The contract in full](../docs/architecture/foundation-contract.md)
- [Storage behind one contract, ADR 0102](../docs/adr/0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md)
- [Actor and workflow responsibilities, ADR 0105](../docs/adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md)
- [Engine checks](tests/README.md)
