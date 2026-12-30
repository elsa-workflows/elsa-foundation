# Running several hosts as a cluster

**Part of:** [Elsa.Foundation.Host package feeds](../foundation-host-feeds.md).

Several hosts that share one database must know about each other, so that a database schema change is only finalized once **every** host can read it. This page shows how to configure that, how to roll out a new module version, and how to see which host is holding a version back.

> **Good to know:** with nothing configured, each host is a cluster of one, and **nothing detects** the misconfiguration of several hosts sharing a database without cluster membership.

## Why a cluster must be declared

With nothing configured each `Elsa.Foundation.Host` is a cluster of one: the in-process membership default, which writes
nothing and counts only itself (spec 183, FR-017, FR-018). Several hosts that share one database must be configured as a
cluster, or each will finalize a feed-loaded EF module's new schema version as soon as it alone can read it, however many
hosts on the older release still write the same rows (spec 183, FR-018a). Nothing detects that misconfiguration.

A cluster is declared by enabling the durable EF membership provider on every host, with the same membership store and a
host id of each host's own ([#2151](https://github.com/elsa-workflows/elsa-foundation/issues/2151); ADR 0078; spec 183,
FR-024):

```bash
Elsa__Cluster__Membership__HostId=foundation-host-a            # distinct per host, stable across its restarts
Elsa__Cluster__Membership__EntityFrameworkCore__Enabled=true
Elsa__Cluster__Membership__EntityFrameworkCore__Provider=PostgreSql
Elsa__Cluster__Membership__EntityFrameworkCore__ConnectionString="Host=db;Database=elsa;Username=elsa;Password=…"
```

- **The keys.** Under `Elsa:Cluster:Membership`: `HostId`, `HeartbeatInterval` (default 10 s), `ExpiryPeriod` (30 s) and
  `SkewAllowance` (5 s); under its `EntityFrameworkCore` subsection: `Enabled`, `Provider` (`Sqlite`, `SqlServer`,
  `PostgreSql` or `MySql`; default the host's `Elsa:Persistence:EntityFramework:Provider`, else `Sqlite`), `ConnectionString`, or `ConnectionName` naming an entry under
  `ConnectionStrings` (with `ConnectionStrings:Elsa` as the fallback), `Schema`, `Pooling` and `CleanupPeriod` (10 min;
  it must exceed the expiry period plus the skew allowance). `ClusterMembershipConfigurationExtensions` in
  `foundation/Cluster/src/EntityFrameworkCore` is the reference.
- **The host id.** It is required once the provider is enabled: a host without one refuses to start, naming
  `Elsa:Cluster:Membership:HostId` (FR-003a). Give each host its own and keep it across restarts; two live processes
  under one id are refused rather than allowed to displace each other (FR-004b). A host restarted after a crash under
  the same id waits until its earlier incarnation's entry expires, at most the expiry period plus the skew allowance,
  before it joins and becomes ready.
- **The shared database.** Every host's membership connection must reach the same primary, never a read replica
  (FR-032). It is normally the database the EF modules' own features use, so each finalization record and the fleet that
  decides it live side by side. SQLite serves several processes on one machine only, which suits development and tests
  (FR-033); use PostgreSQL, SQL Server or MySQL across machines.
- **Locks.** A lock excludes only the processes that reach the same lock store, so a cluster composes
  `DatabaseDistributedLocking` (`Elsa.Locking.Database`), which holds its locks in the shared PostgreSQL, SQL Server or
  MySQL database (#2192). It takes over from `FileSystemDistributedLocking` in a shell that has both. A shell whose locks stay in
  the default, node-local folder of the latter refuses to start once the durable provider is enabled or
  `Elsa:Persistence:EntityFramework:Provider` or the default persistence resource is a database server, naming both ways out: the database lock, or a
  `LocksFolderPath` every host shares. A database that only a module's own `Provider` or a shell's own resource names isn't seen. SQLite has no database lock, so a SQLite composition keeps the file-system lock and is single-node by
  definition: several processes on that machine share one explicit `LocksFolderPath`. What a lock guarantees to a
  `[SingleNodeTask]` is one at a time, at shell start, and no more; see the [Tasks extension points](../../foundation/Tasks/src/Elsa.Tasks/EXTENSION_POINTS.md).
  The git workflow export takes no lock at all: every Writer node exports, and the fast-forward-only push keeps one
  writer per branch (#2197; see the section "Several Writer nodes of one catalog" in
  `modules/Git/src/Elsa.Workflows.Design.Reconciliation.Git/README.md`).
- **Migrations.** The membership table is an EF module of its own (`Cluster.Membership`). Under the default policy the
  first host to start creates it; under `Elsa:Persistence:EntityFramework:Migrate:Policy=Validate` a host isn't ready
  until `dotnet elsa persistence apply` has created it, like any other module.
- **Half a configuration is refused.** Settings under `EntityFrameworkCore` without `Enabled` stop the host at startup,
  naming the key, because a host that meant to join a cluster and silently stayed a cluster of one is exactly the failure
  that looks like success. `Enabled=false` is the explicit way to stay alone.
- **The engine selection is separate.** `Nuplane:Capabilities:ef-provider` still has to be set for the feed-loaded EF
  modules, which Nuplane refuses without it ([Selecting the EF provider engine](pinning-and-closures.md#selecting-the-ef-provider-engine)); each
  module's own `Provider` feature setting chooses the engine it binds, and membership's `Provider` the one its table
  uses. They are normally all the same.
- **Share the Data Protection key ring too.** Membership does not share it. A feed-loaded feature that signs users in
  or checks antiforgery tokens protects them with the host's key ring, so hosts behind one load balancer refuse each
  other's cookies unless every host sets `Elsa:DataProtection:EntityFrameworkCore:Enabled=true` (with its `Provider`,
  and the same database), and a certificate under `Elsa:DataProtection:Certificate` to encrypt the keys at rest. A
  clustered host without it logs a warning as it starts and still starts; a cluster whose features sign nobody in has
  nothing to share. See [Data Protection key ring](../reference/identity-configuration.md#data-protection-key-ring).

**What one host publishes, the others serve.** On PostgreSQL, SQL Server and MySQL, a workflow published on one host can
be started through the API on every host at once. Its HTTP endpoints and event starts, a replacement and an unpublication
reach the other hosts within a few seconds, without a restart, whether or not the hosts have the Scheduling feature. That
feature is the same on every host, since an engine database is bound to it by the first host that starts on it: see
[the deployment profiles](../../docker/profiles/README.md).

**Workflows while the hosts have different releases.** Hosts can be replaced one by one, forward or back, within one major
version. A workflow published on a newer host also runs on the older ones, with the activities each host has. Use what a
release adds (a new activity, or a new input or output of an existing one) only once every host has that release: an older
host can't run it, so it refuses to start such a workflow, and a run that reaches it is set aside as faulted. Its data is
kept. Once every host is upgraded, open the run in Studio. If it offers **Retry failed delivery**, choose that and the run
goes on. It does so for runs that failed at their start, on a timer, on an event, on the result of a background job or on the
end of a child workflow. If it offers only **Resume without retry**, under **Advanced**, what that does depends on the run:

- A run that failed on an HTTP request whose caller waited for the answer waits for a new request.
- A run that failed while it published an event publishes that event again.
- An Ephemeral run that failed after it had waited, but before it was saved, gets what it failed on again.
- A run that failed on several messages at once, such as two events, loses them and can wait forever.

For that last one, and for a run that offers neither because too much arrived after it failed, start the workflow again, or
its parent when the run is a child. The new run does everything from the beginning, also what the old one had already done.

Where Studio offers both, don't choose **Resume without retry**: it drops what the run failed on.

A new outcome isn't refused: an older host never takes it.

Studio shows the activity labels, help texts and options of the newest release, on every host and also after you go back to
the older one.

**Stopping a host.** Tell the host to stop with SIGTERM, as `docker stop`, Docker Compose and Kubernetes do. There is nothing to
drain first: the stop does that, within `ShutdownTimeoutSeconds` (30 by default, one setting for the whole host).

1. At once, the host accepts no new connections and takes no more background jobs.
2. Requests in progress get a third of the time, 10 of the 30 seconds. Then their connections are closed, and the log names each one.
   A request that waits for a background job that has not started yet gets its answer only if another host runs that job in time.
3. The engine saves its runs and gives them to the other hosts. Background jobs that still run get a third of the time to finish.
   After that they are cancelled, and another host starts them again at once. Without another host, they wait for the next start.

The log says when the engine stops, how many jobs it waits for, how many it cancelled and how long the stop took. A warning that
the "deadline killed the drain" means that the host couldn't save everything in time, for example because the database didn't answer.
[The metrics](../monitoring.md) show stopping nodes, active turns and jobs, and forced stops.

A host that is killed, or doesn't finish in time, loses no recorded work. Another host goes on with its runs and jobs about 15 seconds
later, when its leases have run out, and nobody has to do anything. What was under way then happens again. `Send HTTP Request` sends
the same `Idempotency-Key` for it, so that the receiver can recognise it. The exception are workflows with the persistence mode
**Ephemeral**: such a run lives in memory until it waits, fails or starts a background job, and is gone when its host is killed. Use
another mode for work that may not be lost.

Give the host the time that it needs before it is killed:

- **Docker** kills after 10 seconds by default. Use `docker stop --time 40`, or `stop_grace_period: 40s` in Docker Compose.
- **Kubernetes** kills after `terminationGracePeriodSeconds`, 30 by default, and that includes the `preStop` hook. While a pod stops,
  requests still arrive for a few seconds, until every load balancer knows. The host refuses them, so let it wait before it stops:

```yaml
spec:
  terminationGracePeriodSeconds: 50 # 10 for preStop, 30 for ShutdownTimeoutSeconds, 10 to spare
  containers:
    - name: elsa
      lifecycle:
        preStop:
          exec:
            command: ["sleep", "10"]
      readinessProbe:
        httpGet: { path: /health/ready, port: 8080 }
      livenessProbe:
        httpGet: { path: /health/live, port: 8080 }
```

If your jobs or requests take longer than 10 seconds, raise `ShutdownTimeoutSeconds` to three times that, and the grace period with it.

**Rolling a new module version out.** Install the new release of an EF module on one host and it reads the new schema
version, but the version is finalized only once every live host can read it (spec 181). Until then that host writes the
old version, and a feature that needs the new one answers `409` with code `schema-version-not-finalized`, saying it
becomes available once every host can read the version (spec 182); the gate's status names each host that cannot yet
(spec 181, FR-022; `dotnet elsa persistence status` prints it, below). Upgrade the other hosts to the new release by
restarting each on it. Hosts whose shells don't run the workflow engine can also be upgraded in place, because a shell
with the engine [needs a restart](updating-packages.md#what-needs-a-restart). In place, drop the new package into each
host's feed: the host reconciles, reloads its shells onto it, and stops counting the previous release once
nothing on it can run that release any more, although the release stays loaded in the load context Nuplane gave it, which is never unloaded (spec 183, FR-021, amended 2026-09-29; see [Cluster membership and EF module packages](pinning-and-closures.md#cluster-membership-and-ef-module-packages)). A host reports only the
versions every declaration it has not retired reads, so until then it goes on counting as unable to read the new
version. Once the last host is on the new release, the version finalizes on its own and the feature serves on every
host, with no restart of the hosts that already had it. A host that is stopped leaves the fleet; one that crashes is still counted until its
entry expires.

**Seeing which host holds a version back.** One command, from any machine that can reach the shared database, shows the
family's finalization state, names each host that cannot read a pending version, and lists the cluster's members (here
for an example `Orders` module):

```bash
dotnet elsa persistence status --host /app --provider PostgreSql --modules Orders,Cluster.Membership \
  --family Orders --connection-env ELSA_EF_CONNECTION
```

```text
Orders (Orders): finalized at 1.0.0; this host reads [1.0.0, 2.0.0]
  2.0.0: pending, held by nothing; waits for every counted member to read it
    waits for: foundation-host-a (reads 1.0.0)

members: 2 in Cluster.Membership, judged at 2026-09-29T12:00:00Z with a skew allowance of 00:00:05
  foundation-host-a: Active, live, last heartbeat 2026-09-29T11:59:58Z
    Orders: reads 1.0.0
  foundation-host-b: Active, live, last heartbeat 2026-09-29T11:59:58Z
    Orders: reads 1.0.0, 2.0.0
```

Each `waits for` line is a live host that counts toward the version and does not report reading it, with the versions it
does read; a host whose report the tool cannot interpret is named as reading nothing, which blocks the version just as it
blocks the gate. When no member counted here blocks a pending version the line says exactly that, and no more: it is what
this reading of the table shows, not a promise about the next evaluation. The members list every row of the membership
table, so a host that left (`Left`, not counted) or stopped heartbeating (`expired`, not counted) is visible until the
cleanup period removes it. A live member that reports nothing about a family says `reports nothing, so it is not counted
for it` under that family, and one whose row this build cannot interpret shows the status `unknown`, since it did not
state one this tool reads. `--modules` need not name `Cluster.Membership`: the members are read through the host's own
closure whenever it carries the membership module, on the connection the command uses. Three things to know:

- **Liveness is judged on the machine running the command, with a skew allowance the command prints** (`with a skew
  allowance of 00:00:05` above). It is the `--skew-allowance` you give, else the host's `Elsa:Cluster:Membership:SkewAllowance`
  from its `appsettings.json` and the `appsettings.<environment>.json` overlay of `--environment`, else 5 s. Hosts started with
  `--fast-membership` (2 s) or the setting in their process environment (`Elsa__Cluster__Membership__SkewAllowance`) are not
  visible to the command, so pass `--skew-allowance 00:00:02`: with the default, a host killed a moment ago still reads as
  live and blocks the version for three seconds after the hosts themselves count it expired.
- A host with no membership provider in its closure prints `members: this host only (this host's closure carries no cluster
  membership provider)`; one whose database has not had the `Cluster.Membership` migrations applied prints that the table is
  missing, a cluster of one. Pending versions then keep the plain "waits for every counted member" line, since nothing was
  read to name anyone. A host whose tooling predates this reading prints `members: cluster membership not reported by this
  host's tooling`, which says nothing about whether it runs alone.
- With `--skew-allowance` the command needs a host whose `Elsa.Persistence.EntityFrameworkCore` is the release beside it; an
  older host's tooling lists no members and judges no liveness, so the option is simply not sent to it.

The running host reports the same blockers itself: a feature that needs the pending version answers `409` with
`schema-version-not-finalized`, and the Modularity API's Attention items carry the reason (spec 182). There is no separate
status endpoint on `Elsa.Foundation.Host`; the CLI is the operator's view before and beside a running host.

`FoundationHostClusterBootTests` (`foundation/Cluster/tests/EntityFrameworkCore/Tests`) runs this whole sequence on two
built hosts over one SQLite database, and `PostgreSqlFoundationHostClusterTests` (`.../ProviderTests`, in a container) on
one PostgreSQL database.

---

All pages: [Overview](../foundation-host-feeds.md) · [Point the host at a feed](feeds.md) · [Pinning and closures](pinning-and-closures.md) · [Updating packages](updating-packages.md) · [When things fail](failure-modes.md) · [Clustering](clustering.md)
