# PostgreSQL tuning

This page covers the defaults that make a PostgreSQL host fast without extra settings, and the settings that change them.

## One connection string

Name the provider and the connection once, for every module of the host, and put the kernel on PostgreSQL with its own connection string left empty:

```json
"ConnectionStrings": { "Elsa": "<connection string>" },
"Elsa": { "Persistence": { "EntityFramework": { "Provider": "PostgreSql" } } }
```

```json
"WorkflowsRuntimeKernelHosting": { "Provider": "PostgreSql" }
```

A module you add later uses them too. A feature that names its own `Provider` or connection keeps it. One that connects to another engine must name both. Workbench's own `shells.json` does that to keep Structured Logs and OpenTelemetry in a SQLite file.

The kernel then shares the Runtime store's connection. With a shared connection, the host turns on two things by itself:

- **Atomic admission.** A published start writes its birth in the same transaction that checks its publication and the executable's protection.
- **The atomic first turn.** An eligible published workflow runs its first turn on a local owner and commits it in that same transaction. The code decides which workflows are eligible (effect-free first bursts); there is no setting for it.

At startup the host logs one line that names the path it chose. In a database it shares with the Runtime store, the kernel creates its tables beside those of other modules and of the application, in any order. Like every EF module it follows the migration policy: `AutoMigrate` applies its migrations and `Validate` refuses to start when any is pending. It also refuses a database whose [worker indexes](adr/0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md#worker-indexes) are missing or altered, and names the index.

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

While a shell uses a resource, Studio's feature editor refuses to change its features. Edit the configuration and reload the shell instead. The [persistence README](../essentials/src/Persistence/EntityFramework/README.md#shared-persistence-resources) names the features that take part. The kernel still needs its own `Provider`, as above.

## A separate kernel database

Set `WorkflowsRuntimeKernelHosting:PostgresConnectionString` to a different database and the kernel uses it. The reference compose stack in `docker/compose` still uses a separate `elsa_actors` database this way. Published starts then take the two-step path: the start checks its publication and protection in the Runtime database, then commits its birth in the kernel database. Workflows run the same way, with more statements per start and without the atomic first turn. Startup does not refuse this setup. To migrate the kernel from a pipeline, run `dotnet elsa persistence apply --modules ActorFoundation` with its connection, separate or shared; `--all` leaves it out.

## Defaults

| Setting | Default | Notes |
|---|---|---|
| `AtomicAdmission` | On when the connection is shared, off otherwise | `false` turns it off. `true` refuses to start when the connection is not shared. |
| `AtomicFirstTurn` | Follows atomic admission | `false` turns it off. `true` requires atomic admission. |
| `AtomicFirstTurnOwners` | 4 with the atomic first turn, otherwise 1 | One to four. More than one requires the atomic first turn. Four owners also served two-core hosts best when measured. Each owner is a node with connections of its own: on a database with a low connection limit (a small managed tier), set 1 or 2. |
| `AtomicGroupCommit` | On | With more than one owner, the owners' first turns that queue behind two commits in flight go in one transaction. A host under light load commits each first turn at once. `false` commits each owner's first turns on their own. |
| `JobsPerHost` | 64 | Background jobs this host runs at once. A running job holds no connection, but starting, renewing and finishing one uses some: a host under a full load of jobs had 58 connections open at its peak. |
| `JobsPerWorkflow` | 2 | Background jobs of one workflow that run at once, over all hosts. |
| `TenantRequestsPerSecond` | 1000 | Workflow starts this host accepts from one tenant per second, and at once after a quiet second. The same number applies separately to messages and events for workflows. Beyond it the host answers `429` with `Retry-After`. Every host has its own limit, so two hosts accept twice as many. Raise it when a host has CPU and connections to spare while it answers `429` with `reason` `RateLimited`. |

Every Elsa EF module and the kernel add the following Npgsql settings to the PostgreSQL connection string, unless the string already sets them under any spelling:

| Npgsql setting | Default | Why |
|---|---|---|
| `Max Auto Prepare` | 256 | Prepares the hot statements, so PostgreSQL plans each one once per connection. Set `Max Auto Prepare=0` to turn this off, for example behind a pooler that does not support prepared statements. |
| `Auto Prepare Min Usages` | 2 | Prepares a statement on its second use. |
| `Minimum Pool Size` | 4 | Keeps the local owners' connections open while idle. Not added when the string sets a `Maximum Pool Size`. |
| `Options` | `-c jit=off` | Turns JIT compilation off for Elsa's connections. PostgreSQL compiles a statement whose estimated cost passes `jit_above_cost` again on every run, which costs far more than the short statements of the stores take to run. Set `Options=` to send no server options, for example behind a PgBouncer that does not accept them, and turn JIT off on the server instead with `ALTER DATABASE <name> SET jit = off` or `ALTER ROLE <name> SET jit = off`. Not added where the process sets `PGOPTIONS`: Npgsql sends that only when the connection string has no `Options`, so put `-c jit=off` in it there. |

The host-wide [schema](../essentials/src/Persistence/EntityFramework/README.md#putting-elsa-in-its-own-schema-operator-setting) also becomes the connection's `Search Path`, in place of any that the string sets.

All Elsa modules and the kernel apply the same defaults to the same connection string. They therefore keep one pool, and the kernel still sees the same connection string as the Runtime store.

SQLite hosts are unchanged.
