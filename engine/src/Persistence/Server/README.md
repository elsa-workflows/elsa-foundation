# Elsa.Workflows.Engine.Persistence.Server

Node composition and Generic Host lifetime for the workflow engine on PostgreSQL, SQL Server and MySQL.

- `ServerEngineStoreProvider` starts the nodes of a host together with its job workers. Nodes cannot be started without it,
  because their background jobs would wait forever. On a store with held replies
  (the `ReplyProtocol` capability) they take `requests`, the held callers of a Foundation opened with that node as its
  reply node, and refuse to start without them, or with another node's; on any other store they refuse them.
- `ServerHosting.OpenFoundationAsync` opens the Foundation's ingress and reads (`ServerFoundation`).
  With held requests from `CreateRequests`, on a store with held replies, its `RequestAsync` holds the caller until the owner answers or the
  request's deadline passes by database time:
  - `Target.Start` starts a root whose start carries the caller's reply route, and the owner answers it as it answers a
    held direct input, after the commit or, with `ReleaseBeforeCommit`, when the turn ends;
  - `Target.Ref` sends to an exact root reference.

  A start the Foundation does not run (another actor type, an ephemeral spec, a payload) is answered "missing". A repeat
  of an operation reaches what the first one admitted and attaches its caller to nothing: it ends at its own deadline
  with a timeout and the root's status. The node answers through `ServerFoundation.Requests`, in the order it
  sends, so a turn's response reaches its caller before the turn's end.

- `ServerHosting.CreateContext` opens the store that hosts use. It carries operator commands, Native jobs
  with timed settlement, direct held replies, Park and workflow history. The node takes `requests` for held replies.
  `ServerHosting.CreateRequests` makes them before the store is opened, and the host hands the same requests to
  `OpenFoundationAsync` for its edge.
- `ServerHosting.OpenFoundationWithOperatorsAsync` lets a host authorize one-way operator commands for a
  bound scope and exact actor reference. Recover uses the selection from the Park read. A suspended Park refuses Recover
  and still accepts a selected Terminate.
- `ServerHosting.PrepareStoreAsync` readies the store that Elsa ships, after `EngineMigrations` created or
  validated its tables. It writes the starting rows of a new store, or checks that an existing one belongs to this host.
  Open this store with `ServerHosting.CreateContext`, and pass that context to `OpenFoundationAsync`.
  The tables may share a database with other modules.
- The store takes self-sends, actor-owned Delay timers, attached or detached child starts, and sequenced workflow
  history. Timer and Cron start triggers require a schedule-actor host.

The shipped store's tables come from the EF migrations of the `Engine` module, and its marker holds one format
number, `StoreFormat.Current`. A host refuses a store with another number, with pending migrations, or with
a missing or altered [worker index](../../../../docs/adr/0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md#worker-indexes).

## PostgreSQL operations

Keep the owner, request ingress and reads on the same store. Run its migrations before the owners start. Keep PostgreSQL's durability settings, including `fsync`, `synchronous_commit` and
`full_page_writes`, enabled. Server and table tuning is left to the deployment.

An owner can disappear without a word: its machine loses power, or its network drops everything. Its open transaction then still
holds partition rows, and the next owner waits for them. The store has PostgreSQL end a transaction that idles for a lease
(`idle_in_transaction_session_timeout`, set for the transaction only). That does not cover a transaction that is waiting for a lock
at that moment. Turn on `client_connection_check_interval`, so that PostgreSQL notices a lost socket during a query too. The nightly check
[`watchdog owner-exit`](../../../tests/Persistence/EntityFrameworkCore/Conformance/WatchdogChecks.cs) shows the difference.
Its other sessions stay until TCP keepalive ends them, after two hours by default. They count towards `max_connections`, and a session
lock that one of them holds stays taken. Lower `tcp_keepalives_idle` for a cluster.

Start with default table settings. Under representative sustained and burst load, compare inbox backlog with WAL per
commit, checkpoint activity, dead tuples and HOT-update share. Watch the age of open transactions and replication slot
lag when vacuum falls behind. Tune the vacuum cadence or fill factor on a staging copy and measure the change in retained
size, tail latency and recovery time before carrying it into production. The earlier fill-factor measurement used a
prototype schema and short runs.
[Measurement method and tuning trade-offs](https://github.com/elsa-workflows/elsa-foundation/blob/549b116bbc44a5e3e8123d22953d7f810624fdc6/prototypes/kernel-model/POSTGRES.md#tuning-guidance)

## Cross-domain contributions

`ServerFoundation` exposes the [actor read and retention contracts](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#actor-reads-and-retention) from `Elsa.Actors.Core`.
It implements `IActorReads`, `IActorParkInboxReads`, `IActorCommittedStateReads`,
`IActorCommittedRetirementReads`, `IActorSequencedJournalReads` and `IActorLabelCounts` through `RootReads`.
`ServerFoundation.RetentionPolicies` is its `IActorRetentionPolicies`.

`ServerFoundation` implements [`IIngress`](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#actor-ingress)
from `Elsa.Actors.Core`. It takes the tenant from the scope supplied by the host.
