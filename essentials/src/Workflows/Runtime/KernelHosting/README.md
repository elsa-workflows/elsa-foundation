# Workflow kernel hosting

The `WorkflowsRuntimeKernelHosting` feature serves the Foundation host's default shell on the built-in Actor Foundation. Add `Elsa.Workflows.Runtime.KernelHosting`, `Elsa.Workflows.Runtime.KernelHost` and `Elsa.Workflows.Runtime.KernelApi` as package roots in the deployment's Nuplane feed, then add `WorkflowsRuntimeKernelHosting` to the default shell. The feature catalog discovers shell features from package roots. Keep the existing design, publication, executable and trigger binding features enabled. The shell needs the workflow runtime API, workflow HTTP activities and Jint engine. Use `Elsa.Activities.Http` and, for Studio, `Elsa.Activities.Design.Api` from the same package publication as KernelHosting. Include the HTTP package in the deployment's roots so the catalog can discover `ActivitiesHttp` and its HTTP settings export. The Foundation host loads it from the feed.

Set `Provider` to `SQLite` or `PostgreSQL`. For SQLite, set `SqlitePath` to a file on a local volume. Relative paths resolve against the process working directory. For PostgreSQL, set `PostgresConnectionString` through deployment configuration. Use a dedicated database for either provider. The opt-in serves one tenant and one process. Set `Tenant` to the shell's authoring and runtime persistence tenant. Startup restores that tenant's publications and reads pinned artifacts in the same scope. Restart the host to enable, update, or remove the kernel feature. A refused live replacement leaves the active generation serving.

The existing workflow HTTP options supply the route mount, timeout and maximum request size. The synchronous timeout starts when a route matches and covers the request body, actor reply and response delivery. Published Native and Flowchart workflows can start through their HTTP routes, resume through committed mid-flow waits, and dispatch to published child definitions. A wait uses a literal route template with values supplied by the running workflow. A request with no matching wait publishes nothing. The normal run list reads the kernel, and the run history endpoint pages and catches up to retained activity starts and outcomes. Publication still refuses schedule starts.

Automatic deletion is off by default. Set `FinishedRetentionSeconds`, `CancelledRetentionSeconds` or `FaultedRetentionSeconds` to opt in for a terminal status. Use the same policy on PostgreSQL hosts that share a tenant. When the shell starts, it counts already-ended runs that become eligible. A workflow runtime manager in the same tenant can read `GET /runtime/workflows/retention` for the count, effective windows, proposed windows and confirmation. The count is an upper bound because the owner may protect individual runs. A manager without a tenant claim can use the endpoint for the default tenant when authorized there. With more than 100 newly eligible runs, the proposed shortening waits for confirmation. Set `RetentionConfirmation` to the quoted receipt and restart the host to apply the reviewed change. The store records the applied revision and requires a fresh count on activation. If the affected cohort grows beyond the approved count, retrieve a new receipt.

The sweep reads one projected page at a time and sends an exact terminal selection. The owner checks the configured window and the terminal mark again before deleting the run. Unresolved Parks are excluded.

## Atomic PostgreSQL admission

`AtomicPostgresAdmission` is off by default. When it is on, a published Execute start commits its executable pin, its start receipt, its actor birth and its creator message in one PostgreSQL transaction. Without it, the pin commits in its own transaction before the birth, and a cleanup pass releases the pin of a start that never became a birth.

The setting needs the PostgreSQL provider, and Runtime and the kernel must use the same connection string. Composition refuses the setting on SQLite. Startup refuses it when the two connection strings differ or when the Runtime store is not PostgreSQL; by then the kernel store is already installed. Install order matters for a shared database: the Actor Foundation installs only into an empty database, so install it first and let Runtime migrate afterwards.

The exact publication is checked inside that transaction: the activation slot row and the source reference row are read with row share locks. An executable without dependencies is protected by a share lock on its coordination row. An executable with dependencies takes the existing root-write leases and a SERIALIZABLE transaction instead, and still commits everything together. A publication replaced or retracted before those locks are taken refuses the start, and nothing is written.

When storage fails around COMMIT and the outcome cannot be read back within the start budget, Execute answers with an error. It does not answer "busy, retry", because the start may be recorded. Execute returns the same receipt as without the setting. Other start paths (HTTP routes, events, schedules, child workflows, test runs) are unchanged.

## Atomic PostgreSQL first turn

`AtomicPostgresFirstTurn` is off by default and needs `AtomicPostgresAdmission`. When it is on, Execute runs the first burst of an eligible published Balanced workflow on an owner in the receiving host and commits the result in one transaction: executable pin, start receipt, actor birth, first checkpoint and Full history. Execute answers after that COMMIT, and the receipt carries the committed status of the run.

A workflow is eligible when its first burst has no effect outside the workflow and is statically known to end. The rule: at most 32 nodes, every activity type declares `[EffectFree]`, and every input is a literal of at most 4,096 characters. `Sequence`, `Parallel` and `WriteLine` declare it today. Loops, waits, output, scripts, expressions and anything that sends, publishes or calls out are not eligible. Any other workflow takes durable admission as before, and so does an eligible one when no owner in this host holds a partition with room: nothing has run at that point.

A start on this route never waits in memory. A first burst that does not end is not kept by the owner, whatever its wait, and durable admission takes the start, so a timer of such a start is always a row in the store before it fires.

Outcomes of an eligible start:

- Committed: the run is recorded and finished.
- Not committed on the owner, with nothing recorded: Execute admits the same operation through durable admission, and that answer is returned. Causes: the publication was replaced or retracted before the commit locked it (durable admission then answers 409); the burst did not end in the one shape the commit takes, for example it faulted (durable admission runs it again and records the fault); the operation was admitted before (durable admission answers with the first run; Execute mints a new operation id per request today, so this needs a client idempotency key); the start was older than 10 seconds at the commit; the owner's node lease had lapsed in the database while its fence still held.
- Unknown (504): the owner lost its lease or its fence, a storage failure hid the outcome, or the 10 second wait ended. The run may be recorded.

Both routes keep one receipt per operation id, so a repeated operation is answered with the first run whichever route each attempt takes. The first turn keeps its receipt for the same window as durable admission. A start that the owner answers `Refused` with an admission limit is not admitted durably: that refusal is the answer. `Unavailable` goes to durable admission, also when the cause is the tenant's rate on this route; durable admission applies its own limits.

The owner commits a batch in steps under the same fences. Everything that is not such a start commits first, in the ordinary commit. Then the starts commit, one transaction per publication and at most 16 starts per transaction, each with its pins, receipts, births, checkpoints and history. A step that is refused only refuses its own starts; the steps after it still commit.

The first burst runs before the run is recorded, and it runs a second time when durable admission takes the start over. That is why only bursts without external effects are eligible: a console line can be printed twice, or for a start that is then refused.

`AtomicPostgresFirstTurnOwners` (1 to 4, default 1) runs that many independent owners in the host. Each is a node of its own, with its own name, lease, partitions and admission limits; eligible starts rotate over them, so a tenant's inline start rate is counted per owner.

## Ephemeral Execute qualification

Private protocol 125 exercises Ephemeral published Execute through the installed owner. The stock package keeps Ephemeral Execute unavailable. The requester uses the exact published executable in the shell's bound tenant. If the run needs durable storage, the owner pins that published material and settles the first durable turn before returning its readable run ID.

The private response reports `Volatile` after a write-free completion, `Committed` after first durability, `Refused` for a definitive refusal, or `Unavailable` when the local owner could not queue the start. `Unknown` means the requester stopped waiting or ownership was lost after queueing. A commit may still have won, so this response carries no retry hint. Only `Committed` includes a run ID.

Inline admission shares the tenant's start rate with durable requests. A pre-execution rate refusal returns `429` with `Retry-After`. A full partition can still finish a write-free run. A start that needs durable storage must pass the partition backlog check before preparation. If that check refuses the promotion, the response has no retry hint because authored work may have run.

The receiving owner also limits pending inline starts by count and by 64 MiB of retained creator data. It charges the input and definition as UTF-16 plus 8 KiB per capture for bounded envelope and receipt overhead. Native captures reference the shared immutable executable. The reservation stays with the receipt through short waits and ends on completion, promotion or ownership loss. Placement spreads new actor names across owned partitions below high water, excluding partitions being handed over. If all eligible partitions are above high water, write-free execution can still proceed.

If the first turn faults before sealing model state, the owner can commit a Park with the exact original input. An operator's selected Recover retries that uncommitted turn. The store verifies the input against the root's creation fingerprint. The details API reports `Ephemeral` for these committed runs and for ordinary promotions, with boundary-level inspection.

After a volatile checkpoint exists, incident recovery preserves the bounded local mailbox in order. Due inputs remain eligible for the selected Recover and later timers keep their original deadlines. A short timed job can remain volatile until its callback or deadline wins. Promotion commits that winner before the workflow handles it. A mailbox with a timed job and independent local inputs commits before the mixed work begins so an ordinary Park can preserve the job's registration. Run private protocol 125 with owners built from the same revision when exercising these paths.
