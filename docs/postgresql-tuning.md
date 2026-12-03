# PostgreSQL tuning

This page covers the defaults that make a PostgreSQL host fast without extra settings, and the settings that change them.

## One connection string

Configure one connection string, `ConnectionStrings:Elsa`. Put the Runtime store and the kernel on PostgreSQL, and leave the kernel's own connection string empty:

```json
"WorkflowsRuntimeKernelHosting": { "Provider": "PostgreSql" },
"WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence": { "Provider": "PostgreSql" }
```

The kernel then shares the Runtime store's connection. With a shared connection, the host turns on two things by itself:

- **Atomic admission.** A published start writes its birth in the same transaction that locks its publication. A start needs no per-start executable pin.
- **The atomic first turn.** An eligible published workflow runs its first turn on a local owner and commits it in that same transaction. The code decides which workflows are eligible (effect-free first bursts); there is no setting for it.

At startup the host logs one line that names the path it chose.

## A separate kernel database

Set `WorkflowsRuntimeKernelHosting:PostgresConnectionString` to a different database and the kernel uses it. Published starts then take the pin-first path: each start writes an executable pin before its birth. Workflows run the same way, with more statements per start. Startup does not refuse this setup.

## Defaults

| Setting | Default | Notes |
|---|---|---|
| `AtomicPostgresAdmission` | On when the connection is shared, off otherwise | `false` turns it off. `true` refuses to start when the connection is not shared. |
| `AtomicPostgresFirstTurn` | Follows atomic admission | `false` turns it off. `true` requires atomic admission. |
| `AtomicPostgresFirstTurnOwners` | min(4, processor count) with the atomic first turn, otherwise 1 | One to four. More than one requires the atomic first turn. |

Every Elsa PostgreSQL connection adds the following Npgsql settings to its connection string, unless the connection string already sets them under any spelling:

| Npgsql setting | Default | Why |
|---|---|---|
| `Max Auto Prepare` | 256 | Prepares the hot statements, so PostgreSQL plans each one once per connection. Set `Max Auto Prepare=0` to turn this off, for example behind a pooler that does not support prepared statements. |
| `Auto Prepare Min Usages` | 2 | Prepares a statement on its second use. |
| `Minimum Pool Size` | 4 | Keeps the local owners' connections open while idle. |

All Elsa modules and the kernel apply the same defaults to the same connection string. They therefore keep one pool, and the kernel still sees the same connection string as the Runtime store.

SQLite hosts are unchanged.
