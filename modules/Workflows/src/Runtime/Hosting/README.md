# Workflow engine hosting

The `WorkflowsRuntimeHosting` feature serves the Foundation host's default shell on the workflow engine. Add `Elsa.Workflows.Runtime.Hosting`, `Elsa.Workflows.Engine.Serving` and `Elsa.Workflows.Runtime.Api` as package roots in the deployment's Nuplane feed, then add `WorkflowsRuntimeHosting` to the default shell. The feature catalog discovers shell features from package roots. Keep the existing design, publication, executable and trigger binding features enabled. The shell needs the workflow runtime API, workflow HTTP activities and Jint engine. Use `Elsa.Activities.Http` and, for Studio, `Elsa.Activities.Design.Api` from the same package publication as EngineHosting. Include the HTTP package in the deployment's roots so the catalog can discover `ActivitiesHttp` and its HTTP settings export. The Foundation host loads it from the feed.

Set `Provider` to `PostgreSQL`, `SqlServer`, `MySQL` or `SQLite`. SQLite is for local development. For a database server, set `ConnectionString` through deployment configuration. The database may be the one the rest of Elsa uses; the engine's tables then sit beside the others. Several hosts may share it. For SQLite, set `SqlitePath` to a file of its own on a local volume. Relative paths resolve against the process working directory, and one process uses the file. The feature serves one tenant.

A SQL Server database needs `ALLOW_SNAPSHOT_ISOLATION` and `READ_COMMITTED_SNAPSHOT`. Without them the host refuses to start and prints the commands that switch them on. Elsa never changes these settings itself. Set `Tenant` to the shell's authoring and runtime persistence tenant. Startup restores that tenant's publications and reads pinned artifacts in the same scope. Enabling, updating or removing the engine feature takes effect when the shell [reloads](../../../../../docs/host-feeds/updating-packages.md#what-needs-a-restart), or on SQLite when the host restarts. A refused reload leaves the old shell serving.

The existing workflow HTTP options supply the route mount, timeout and maximum request size. The synchronous timeout starts when a route matches and covers the request body, actor reply and response delivery. Published Native and Flowchart workflows can start through their HTTP routes, resume through committed mid-flow waits, and dispatch to published child definitions. A wait uses a literal route template with values supplied by the running workflow. A request with no matching wait publishes nothing. The normal run list reads the engine, and the run history endpoint pages and catches up to retained activity starts and outcomes. Publication still refuses schedule starts.

Automatic deletion is off by default. Set `FinishedRetentionSeconds`, `CancelledRetentionSeconds` or `FaultedRetentionSeconds` to opt in for a terminal status. Use the same policy on all hosts that share a tenant. When the shell starts, it counts already-ended runs that become eligible. A workflow runtime manager in the same tenant can read `GET /runtime/workflows/retention` for the count, effective windows, proposed windows and confirmation. The count is an upper bound because the owner may protect individual runs. A manager without a tenant claim can use the endpoint for the default tenant when authorized there. With more than 100 newly eligible runs, the proposed shortening waits for confirmation. Set `RetentionConfirmation` to the quoted receipt and reload the shell, or on SQLite restart the host, to apply the change. The receipt confirms the windows, so it stays valid while more runs end. Another change of the policy needs a new receipt.

Every node sweeps once a minute, oldest run first, until no expired run is left. It offers eight runs at a time, because a run waits behind the deletes that its owner already has. The owner checks the configured window and the terminal mark again before deleting the run. Unresolved Parks are excluded.

For the standalone runtime selection, see [in-process engine hosting](../../../../../engine/src/Hosting/README.md).

## Prepared statements on PostgreSQL

The engine sends a small, fixed set of statements many times. PostgreSQL parses and plans a statement on every call unless it is prepared.

Set `Max Auto Prepare` (256 is enough) on the PostgreSQL connection string given to Runtime and to the engine. Npgsql then prepares each statement a connection sends repeatedly, and PostgreSQL can keep its plan. Without the setting every statement is planned on every call; the costliest is the validation in the pin that opens each engine transaction. The engine does not prepare statements on its own. It cannot prepare the pin, whose statements must be parsed one after the other. Preparing a few other statements on a connection that prepares nothing else costs more than it saves, because Npgsql then resets the session with seven statements where it sent one, each time the connection returns to the pool.

A connection pooler in transaction mode in front of PostgreSQL must support prepared statements (PgBouncer 1.21 or later with `max_prepared_statements`) or be bypassed. The engine needs a direct session for other reasons too: advisory locks and notifications.

A prepared statement is still planned again on every call when PostgreSQL keeps preferring a plan made for the values it is given. That happens to statements that take their rows as a list in a parameter. Three groups of them have one good plan whatever the list holds, and their transactions ask for generic plans (`plan_cache_mode = force_generic_plan`) without sequential scans (`enable_seqscan = off`):

- the load of the actors that an owner works on, which seeks each by key;
- the owner's poll, which takes its owned partitions and epochs as arrays and is the same statement for every owner. Its generic plan reads the same rows and pages as a custom one (`pg-root-poll-plan`), and planning it took 7.5 ms against 0.2 ms of execution;
- the owner's commit, which finds every row by key (`pg-playback-plan`).

Without the second setting PostgreSQL reads a whole table when that seems cheaper than a seek for each key. It does so when one partition has most of the messages, and in a new database, because it keeps a plan that it made while a table was small. Both settings stay on until the transaction ends, so what else it reads has to seek by key too.

Other engine statements keep PostgreSQL's own choice, because some depend on partial indexes that a generic plan cannot use.

The statements of the owner's commit take every value as a parameter. Their text depends only on the number of rows, which is 1, 2 or 4, and more rows are one JSON parameter.

## Background jobs

Every host runs background jobs, also those of workflows that another host owns. With `JobPools` it runs only the jobs of the [worker pools](../../../../../docs/architecture/job-workers.md#worker-pools) that it names. `JobsPerHost` (64) limits how many this host runs at once, and `JobsPerWorkflow` (2) how many of one workflow run at once over all hosts. Raise `JobsPerHost` when the host has CPU and memory left and the log says that the job queue is full. `JobAttempts` and `Jobs` limit how often [failed jobs](../../../../../docs/architecture/job-workers.md#a-job-that-fails) run again, and `LostJobAttempts` (10) how often a job runs again after its host was lost. See [what is built](../../../../../docs/architecture/job-workers.md#what-is-built) for failures, shutdown and the full queue.

## Published starts reach their owner at once

A published start that is admitted durably is a row the request edge writes into its owner's inbox. On PostgreSQL the node that received the request sends a notification with the start's partition as soon as the admission has committed, and the node that holds that partition reads its inbox at once. Each node keeps one session listening for these notifications and opens another when it has a hint to send. Both sit outside the connection pool and need a direct session: a pooler in transaction mode does not pass notifications. The hint is best effort: a lost one costs the wait for the owner's periodic poll, one second by default, and nothing else. A node that cannot listen reports the failure as a loop error and keeps running on the poll. Event starts, held starts and messages to a running workflow send no hint yet. SQLite serves one process and needs none.

SQL Server and MySQL have no notifications that fit. There a node writes the hint as a row in `elsa_engine_node_signal`, and every node reads the new rows every 50 ms. A node that finds nothing doubles its interval, up to 400 ms.

## Atomic admission

Atomic admission and the atomic first turn run on engine stores that can write on the Runtime store's transaction: every database server. On the Runtime side, `AdmissionRowLock` holds what differs per engine: row share locks under READ COMMITTED on a server, SERIALIZABLE with fence updates on SQLite, and how the admission transaction is lent to the engine's write.

`AtomicAdmission` is on by default when Runtime and the engine share one connection string to a database server, and off otherwise (see [PostgreSQL tuning](../../../../../docs/postgresql-tuning.md)). When it is on, a published Execute start commits its start receipt, its actor birth and its creator message in one transaction, together with its executable protection. Without it, the protection commits in its own transaction before the birth.

The setting needs a database server, and Runtime and the engine must use the same connection string. An engine with no `ConnectionString` takes the Runtime store's. Composition refuses an explicit `true` on SQLite, and startup refuses it when the two connection strings differ. An engine that shares the Runtime store's database installs its store in the Prepare phase, before the EF modules migrate, and installs beside tables that other modules or host-owned migrations created earlier; it refuses only a database that already holds one of its own tables without its store marker. A dedicated engine database must be empty or hold the engine's own store.

The exact publication is checked inside that transaction: the activation slot row and the source reference row are read with row share locks. An executable without dependencies is protected by a share lock on its coordination row. An executable with dependencies takes the existing root-write leases and a SERIALIZABLE transaction instead, and still commits everything together. A publication replaced or retracted before those locks are taken refuses the start, and nothing is written.

When storage fails around COMMIT and the outcome cannot be read back within the start budget, Execute answers with an error. It does not answer "busy, retry", because the start may be recorded. Execute returns the same receipt as without the setting. Other start paths (HTTP routes, events, schedules, child workflows, test runs) are unchanged by this setting.

## Atomic first turn

`AtomicFirstTurn` follows `AtomicAdmission` by default and needs it. When it is on, Execute and an HTTP request that starts a workflow run the first turn of an eligible published Balanced workflow on an owner in the receiving host and commit the result in one transaction: executable protection, start receipt, actor birth, first checkpoint, history, output, and what the turn leaves behind when it waits: its timers, event waits and background jobs. The caller is answered after that COMMIT, also an HTTP request that doesn't wait for a response. The receipt of Execute carries the committed status of the run; an HTTP request gets the response of the workflow.

A workflow is eligible when its first turn can be thrown away and run again without anyone outside noticing. The rule covers every activity in the workflow, because the first turn may reach any of them:

- the activity declares `[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]`, only arranges other activities, or runs in the background, so that it only starts after the commit;
- it doesn't use the workflow state directly, has no secret reference and names no workflow that it may start;
- no variable, input, output or result is kept by a storage driver of the host.

Any other workflow takes durable admission, and so does an eligible one when no owner in this host holds a partition with room: nothing has run at that point. So does a start under an activation strategy that allows one run at a time.

The owner never keeps such a start in memory for its wait. From the commit on the run is an ordinary durable run: its owner fires a committed timer from memory, and after a crash another owner reads the row. A host that stops before the commit leaves nothing of the run, and its caller loses the connection.

Outcomes of an eligible start:

- Committed: the run is recorded. It is finished or faulted, or it is Running and waits.
- Not committed on the owner, with nothing recorded: the host admits the same operation through durable admission, and that answer is returned. Causes: the publication was replaced or retracted before the commit locked it (durable admission then answers 409); the operation was admitted before (durable admission answers with the first run; Execute mints a new operation id per request today, so this needs a client idempotency key); the start was older than 10 seconds at the commit.
- Unknown (504 from Execute, 503 for an HTTP request): the owner lost its lease or its fence, a storage failure hid the outcome, or the 10 second wait ended. The run may be recorded.

Both routes keep one receipt per operation id, so a repeated operation is answered with the first run whichever route each attempt takes. The first turn keeps its receipt for the same window as durable admission. An admission limit is no reason to refuse a start at once: durable admission can place it with an owner that has room, answer a repeated operation with its first run, or refuse it with the time to wait. Both routes share the tenant's rate. A start that ran its first turn on the owner and is then admitted durably counts twice, because it runs twice.

The owner commits a batch in steps under the same fences. Everything that is not such a start commits first, in the ordinary commit. Then the starts commit, one transaction per publication and at most 16 starts per transaction, each with its pins, receipts, births, checkpoints and history. A step of starts that is refused refuses only its own starts, which then go to durable admission; the steps after it are tried on their own. Every step is checked against the lease budget of the whole batch, so a step that comes too late is refused. When a step fails after an earlier step of the same batch committed, the owner treats the outcome as unknown and recovers from the store; starts of that batch that have no answer yet get 504, also when their own step committed.

The first turn runs before the run is recorded, and it runs a second time when durable admission takes the start over. That is why only workflows without external effects in a turn are eligible: a console line can be printed twice, or for a start that is then refused.

`AtomicFirstTurnOwners` (1 to 8; by default 4 with the atomic first turn, otherwise 1) runs that many independent owners in the host. Each is a node of its own, with its own name, lease and partitions; eligible starts rotate over them. The owners share the host's admission limits, so their number does not change what a tenant may start (`TenantRequestsPerSecond`).

With more than one owner, the owners share their steps of starts under load (group commit, `AtomicGroupCommit`, on unless set to false). Two commits may be in flight at once. A step that finds one of those places free commits at once, on its own, so a lightly loaded host waits for nothing. Steps that arrive while both are taken wait; when a commit returns, the oldest of them leads the next group with the waiting steps that follow, up to 64 starts, written as one set of statements in one transaction. A group, like one owner's step, may start several publications: the Runtime protection locks the slot, source and protection row of each in that transaction, in one fixed order. Two attempts of one operation never share a group. Each owner keeps its own fences, lease and step deadline, and the transaction commits only when every one of them still holds. A group is all-or-nothing: when it does not land, each step then commits on its own, as without the group, so a moved fence or a refused start affects only its own owner or start. A step of several publications that is refused tries again with one step per publication, so a retracted publication refuses only its own starts. When the outcome of a group commit is unknown, every owner in the group recovers from the store.

## Ephemeral Execute qualification

Private protocol 125 exercises Ephemeral published Execute through the installed owner. The stock package keeps Ephemeral Execute unavailable. The requester uses the exact published executable in the shell's bound tenant. If the run needs durable storage, the owner pins that published material and settles the first durable turn before returning its readable run ID.

The private response reports `Volatile` after a write-free completion, `Committed` after first durability, `Refused` for a definitive refusal, or `Unavailable` when the local owner could not queue the start. `Unknown` means the requester stopped waiting or ownership was lost after queueing. A commit may still have won, so this response carries no retry hint. Only `Committed` includes a run ID.

Inline admission shares the tenant's start rate with durable requests. A pre-execution rate refusal returns `429` with `Retry-After`. A full partition can still finish a write-free run. A start that needs durable storage must pass the partition backlog check before preparation. If that check refuses the promotion, the response has no retry hint because authored work may have run.

The receiving owner also limits pending inline starts by count and by 64 MiB of retained creator data. It charges the input and definition as UTF-16 plus 8 KiB per capture for bounded envelope and receipt overhead. Native captures reference the shared immutable executable. The reservation stays with the receipt through short waits and ends on completion, promotion or ownership loss. Placement spreads new actor names across owned partitions below high water, excluding partitions being handed over. If all eligible partitions are above high water, write-free execution can still proceed.

If the first turn faults before sealing model state, the owner can commit a Park with the exact original input. An operator's Retry delivers that start again. The details API reports `Ephemeral` for these committed runs and for ordinary promotions, with boundary-level inspection.

After a volatile checkpoint exists, incident recovery preserves the bounded local mailbox in order. Due inputs remain eligible for the selected Recover and later timers keep their original deadlines. A run that starts a background job commits first, because any host may run the job. Run private protocol 125 with owners built from the same revision when exercising these paths.
