# PostgreSQL tuning

This page covers the defaults that make a PostgreSQL host fast without extra settings, the settings that change them, and what a host then reaches.

## One connection string

To run Workbench from source, set `ConnectionStrings__Elsa` in your environment to the connection string for a **dedicated development database**. The `postgresql` launch profile applies migrations and seeds the demo administrator. Keep credentials out of `launchSettings.json`. From the repository root, run

```sh
dotnet run --project hosts/src/Elsa.Workbench.Host --launch-profile postgresql
```

Check `http://localhost:5095/health/ready` and look for `The engine shares the Runtime store's connection` in the startup log. Readiness alone can also mean the engine is using its own SQLite file.

The profile selects PostgreSQL for the EF modules, distributed locks and workflow engine. To make the same selection in the default Workbench shell without a launch profile, supply these environment variables alongside `ConnectionStrings__Elsa` and leave the engine's own connection string empty.

```text
Elsa__Persistence__EntityFramework__Provider=PostgreSql
CShells__Shells__default__Features__DatabaseDistributedLocking__Provider=PostgreSql
CShells__Shells__default__Features__WorkflowsRuntimeHosting__Provider=PostgreSql
```

Database locks coordinate hosts that share a database. Workbench refuses to start with its default local file locks on a shared database.

For passwordless connections to Azure, see [Azure databases](azure-database-identity.md).

New EF modules inherit the host provider and connection. A feature that names its own `Provider` or connection keeps it. One that connects to another engine must name both. Workbench's own `shells.json` does that to keep Structured Logs and OpenTelemetry in a SQLite file.

The engine then shares the Runtime store's connection. With a shared connection, the host turns on two things by itself:

- **Atomic admission.** A published start writes its birth in the same transaction that checks its publication and the executable's protection.
- **The atomic first turn.** An eligible published workflow that is started by Execute or by an HTTP request runs its first turn on a local owner and commits it in that same transaction. The code decides which workflows are eligible: no activity has an effect outside the workflow, other than a background job, which starts after the commit. There is no setting for it.

At startup the host logs one line that names the path it chose. In a database it shares with the Runtime store, the engine creates its tables beside those of other modules and of the application, in any order. Like every EF module it follows the migration policy: `AutoMigrate` applies its migrations and `Validate` refuses to start when any is pending. It also refuses a database whose [worker indexes](adr/0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md#worker-indexes) are missing or altered, and names the index.

## A named database for the module stores

In Foundation Host and Workbench, a persistence resource can select another database for the Runtime, Design, Publishing, Decisions, Structured Logs and OpenTelemetry stores:

```json
{
  "ConnectionStrings": { "Shared": "<connection string>" },
  "Elsa": {
    "Persistence": {
      "DefaultResource": "primary",
      "Resources": {
        "primary": { "Provider": "PostgreSql", "ConnectionName": "Shared" }
      }
    }
  }
}
```

Remove `Provider`, `ConnectionName` and `ConnectionString` from those features: a shell that sets both refuses to start. Workbench's own `shells.json` sets a provider and a connection string on the Structured Logs and OpenTelemetry stores, so remove those too.

While a shell uses a resource, Studio's feature editor refuses to change its features. Edit the configuration and [reload the shell](host-feeds/updating-packages.md#what-needs-a-restart) instead. The [persistence README](../foundation/Persistence/src/EntityFrameworkCore/README.md#shared-persistence-resources) names the features that take part. The engine still needs its own `Provider`, as above.

## A separate engine database

Set `WorkflowsRuntimeHosting:ConnectionString` to a different database and the engine uses it. The reference compose stack in `docker/compose` still uses a separate `elsa_engine` database this way. Published starts then take the two-step path: the start checks its publication and protection in the Runtime database, then commits its birth in the engine database. Workflows run the same way, with more statements per start and without the atomic first turn. Startup does not refuse this setup. To migrate the engine from a pipeline, run `dotnet elsa persistence apply --modules Engine` with its connection, separate or shared; `--all` leaves it out.

## Defaults

| Setting | Default | Notes |
|---|---|---|
| `AtomicAdmission` | On when the connection is shared, off otherwise | `false` turns it off. `true` refuses to start when the connection is not shared. |
| `AtomicFirstTurn` | Follows atomic admission | `false` turns it off. `true` requires atomic admission. |
| `AtomicFirstTurnOwners` | 4 with the atomic first turn, otherwise 1 | One to eight. More than one requires the atomic first turn. Four owners also served two-core hosts best when measured. More than four can help a host that has processor time left while it waits for a database on another server. Each owner is a node with connections of its own, two of them always open for signals: on a database with a low connection limit (a small managed tier), set 1 or 2. |
| `AtomicGroupCommit` | On | With more than one owner, the owners' first turns that queue behind two commits in flight go in one transaction. A host under light load commits each first turn at once. `false` commits each owner's first turns on their own. |
| `JobsPerHost` | 64 | Background jobs this host runs at once. A running job holds no connection, but starting, renewing and finishing one uses some: a host under a full load of jobs had 58 connections open at its peak. |
| `JobsPerWorkflow` | 2 | Background jobs of one workflow that run at once, over all hosts. |
| `TenantRequestsPerSecond` | 1000 | Workflow starts this host accepts from one tenant per second, and at once after a quiet second. The same number applies separately to messages and events for workflows. Beyond it the host answers `429` with `Retry-After`. Every host has its own limit, so two hosts accept twice as many. Raise it when a host has CPU and connections to spare while it answers `429` with `reason` `RateLimited`. |

Every Elsa EF module and the engine add the following Npgsql settings to the PostgreSQL connection string, unless the string already sets them under any spelling:

| Npgsql setting | Default | Why |
|---|---|---|
| `Max Auto Prepare` | 256 | Prepares the hot statements, so PostgreSQL plans each one once per connection. Set `Max Auto Prepare=0` to turn this off, for example behind a pooler that does not support prepared statements. |
| `Auto Prepare Min Usages` | 2 | Prepares a statement on its second use. |
| `Minimum Pool Size` | 4 | Keeps the local owners' connections open while idle. Not added when the string sets a `Maximum Pool Size`. |
| `Options` | `-c jit=off` | Turns JIT compilation off for Elsa's connections. PostgreSQL compiles a statement whose estimated cost passes `jit_above_cost` again on every run, which costs far more than the short statements of the stores take to run. Set `Options=` to send no server options, for example behind a PgBouncer that does not accept them, and turn JIT off on the server instead with `ALTER DATABASE <name> SET jit = off` or `ALTER ROLE <name> SET jit = off`. Not added where the process sets `PGOPTIONS`: Npgsql sends that only when the connection string has no `Options`, so put `-c jit=off` in it there. |

The host-wide [schema](../foundation/Persistence/src/EntityFrameworkCore/README.md#putting-elsa-in-its-own-schema-operator-setting) also becomes the connection's `Search Path`, in place of any that the string sets.

All Elsa modules and the engine apply the same defaults to the same connection string. They therefore keep one pool, and the engine still sees the same connection string as the Runtime store.

SQLite hosts are unchanged.

## What a host reaches

Measured on 26 December 2026 with a 4.0 preview build (commit `a7b71780d2`), in `Balanced` mode with default settings: hosts with 4 dedicated cores each, PostgreSQL 16 on a server of its own with 8 cores, and callers of the Execute API that wait a second after a refusal. Each number is the mean of two rounds.

| Workflow | One host | Two hosts | Host CPU per run | Database CPU per run |
|---|---|---|---|---|
| Plain steps with an expression | 387 runs a second | 748 | 7 ms | 4 ms |
| One **Send HTTP Request** | 104 | 215 | 27 ms | 15 to 20 ms |
| Three **Send HTTP Request** in a row | 41 | 90 | 65 to 74 ms | 35 to 56 ms |

Use these numbers to size a cluster, not as a promise for other hardware.

- **With one or two hosts, a host is the limit, not the database.** At these rates each host used about 2.8 of its 4 cores, and the database at most 3.7 of its 8. Add hosts for more runs: every workflow has one owning host, and any host runs any background job, so a second host gave about twice the runs (1.9 to 2.2 times). More than two hosts were not measured.
- **All hosts share the database.** Multiply the runs a second you expect by the database CPU per run, and give the database server about twice that many cores: in these runs it never used more than half of its 8. With one host it used about two cores for every three that the host used, with two hosts about one for every two.
- **A background activity costs about as much as three plain runs.** Its job is saved with the workflow's turn. A host then takes it and saves its result, and the workflow's owner applies the result, each in a transaction of its own, so that a host that stops at any point leaves work another host can finish.
- **A host that is offered more than it can finish refuses starts** with `429` and a `Retry-After` header. A workflow's own HTTP endpoint answers `503` with the same header when the host is busy. The host refuses before it writes anything, so a caller can safely try again after that time. [How a workflow executes](how-a-workflow-executes.md) lists the other answers a start can get. The runs above were measured under such an overload.
