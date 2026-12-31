# Ownership and fencing

> **Approved design, with conditions.** Gate 2 granted design approval on 18 November 2026 at
> `addffea7c850063d1ebe710b07866ff1640a93cb` ([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-6990560103)). The implementation evidence is owed at K1 to K12,
> and the [gate 2 conditions](../program-goals/clean-slate-kernel.md#gate-2-conditions) stay open until it lands.
>
> **Amendment, 19 November 2026: the node lease, approved with conditions.** The owner replaced the per-partition
> lease renewal with a node-level heartbeat ([register](decisions.md#the-node-lease-amendment-19-november)). The
> independent architecture review approved it with conditions on its delta pass at `170ac1f7c`
> ([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7006654424); [first pass](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7005856502)); its condition is NL-C1 in the plan's
> [gate 2 conditions](../program-goals/clean-slate-kernel.md#gate-2-conditions). Milestone K1b builds it. Fences stay
> per partition: what moves to the node is the lease, which only decides who may take.

A runtime places each partition on a node. A lease, held by the node, helps it decide who should work there. The database fence decides whose changes can become durable. One partition holds many instances, so one fence can protect a batch of their turns.

The runtime may briefly activate the same partition twice. Each owner serializes an actor's turns within its process.
At takeover an already-running turn may finish after the replacement has started. The fence accepts only the current
owner's commit. [Foundation contract, FC-1](foundation-contract.md#what-a-foundation-adapter-must-supply)

## Why a lease is not enough

An owner can pause after checking its lease and resume after another node takes the partition. A network split can leave it unable to hear that it has been replaced. A slow packet can reach the database after the sender loses ownership. Clock skew can make two nodes disagree about whether a deadline has passed.

A timer in the owner cannot recall those packets or stop an effect that already started. The local lease-deadline guard reduces new work after the owner's conservative deadline, but it is not the authority for a database commit. External effects remain at least once; they need idempotency or reconciliation where repetition matters.

Lease expiry makes a partition eligible for a take. It does not by itself make an already-sent commit invalid. The change of epoch at a successful take fences that commit out.

## The partition record

| Field | Purpose |
|---|---|
| `id` | The ownership scope: one partition. |
| `owner` | The process that took it, named uniquely per process start, so a restarted process is a new owner (finding F9); used for placement, release and recovery. |
| `epoch` | A generation incremented by every successful take, including a retake by the same process. |
| `position` | The last allocated journal position in this partition. |

The partition record carries no lease. Each process has one node record, and its lease covers every partition the
process owns:

| Field | Purpose |
|---|---|
| `id` | The process name, the value partitions store as `owner`. |
| `seen_at` | Database time of the last renewal; membership counts the nodes renewed inside its window. |
| `lease_until` | Database time until which no other process may take this process's partitions. |

A take conditionally updates the partition row. It accepts an unowned partition, a partition whose owner's node record
is missing or has `lease_until` before database time when the take reads the lease, or a retake by the recorded
owner. It increments the epoch and returns the resulting position. The successful update and the reading of that
position must be one atomic operation or transaction. The same transaction renews the taker's own node record, so a
process never holds a partition it took under an expired lease of its own.

The take reads the owners' node records without locking them. A renewal that commits after the take read an expired
lease is too late for the partitions that take changed, and it keeps every partition the take left alone. Such a take
also counts a death on the partitions it moved, by its read; a race between a renewal and a take can therefore cost
one death count, and the fence, not the count, protects correctness. Safety does
not rest on that read: the epoch the take increments fences the previous owner out, as before.

The relational stores read leases at READ COMMITTED in the take transaction. MongoDB reads the owners' leases from the
primary outside the transaction snapshot, before any writes. A renewal between the snapshot's partition read and this
lease read then counts as live. A concurrent change to a partition document still conflicts with the take's write.

**A take that changes zero rows returns nothing.** It has acquired no authority and must not return a separately read position as though it had succeeded. A take that succeeds learns the true position, including any commit that finished before it.

## The commit fence

An owner preparing a batch remembers epoch `e` and position `n`. If the batch writes `k` journal rows, its transaction conditionally performs the equivalent of:

```sql
UPDATE partition
SET position = n + k
WHERE id = p AND epoch = e AND position = n;
```

Exactly one row must match. The same transaction writes the instance snapshots, checks their expected revisions, consumes messages, inserts outgoing messages, changes subscriptions and writes journal rows at positions `n + 1` through `n + k`. If the fence does not match, the entire transaction rolls back.

This is a compare-and-swap on the partition record. The instance revision guards and consumed-row counts remain part of the contract; a partition fence does not replace them. See the [storage model](storage-model.md) for the row invariants and query paths.

A batch that writes no journal rows has `k = 0`. This includes a batch of seen marks only and can include turns at Minimal history. Its fence still checks and locks every touched row at the epoch and expected position, but does not advance the journal: the store sends the unchanged update, which matches one row on every engine. The fence renews no lease: the node's heartbeat does. On MongoDB, where a transaction that only reads a document does not conflict with a later write to it, the fence still writes each touched partition document (it increments a fence count), so a concurrent take conflicts with it.

## Why epoch and position

The epoch identifies an ownership generation. An old owner cannot commit after a successful take has incremented it, even when the journal position has not moved.

The position's main job is to allocate gapless, ordered journal positions within each partition. Deleting an instance can later remove its earlier journal rows while preserving that high-water mark, so surviving rows can have gaps. It also checks the owner's belief about that journal's end. The two fields answer different questions: *which generation prepared this?* and *at which journal position?*

A lost answer illustrates the distinction:

1. An owner sends a batch at `(epoch 7, position 20)` that would write one journal row.
2. The connection breaks before the owner learns whether it committed. The database may be at position 20 or 21.
3. The owner discards its memory and resets. A successful new take increments the epoch and returns the actual position.
4. The old batch cannot commit under epoch 7 after that take. Recovery loads committed state under the new generation.

**The reset and its epoch-changing take prevent a second commit after an unknown outcome.** The owner must not guess the result and continue. If that reset were missing, the position predicate would reject a retry at position 20 when the first batch had advanced it to 21. That is a useful additional check, not a substitute for reset: a batch with no journal rows may leave the position unchanged.

## A take racing a stale commit

The partition record orders the two transactions. On relational engines, a successful conditional update holds a write lock until its transaction ends; the table below describes that locking case.

| Order at the partition row | Result |
|---|---|
| The old commit obtains the row first. | Its writes either commit together or roll back. A take waits. If it subsequently succeeds, it receives the position left by that transaction and increments the epoch. A still-valid lease of the owner's node record can instead make that take decline. |
| The take obtains the row first. | It increments the epoch and commits. The old commit waits, then finds its expected epoch no longer matches. Its entire transaction rolls back. |

MongoDB can instead reject a competing transaction immediately with a transient write conflict. Its caller retries; a successful take still changes the epoch before a stale commit can land. It need not wait for the winner as a relational lock contender does.

The fence need not be the first SQL statement for this safety argument: writes made earlier in the same transaction must roll back when the fence fails. Statement order does matter for contention and deadlocks.

The fence is the first statement of the commit's one command, so the partition row is the commit's first lock, as it is the take's. A stale commit waits on the partition row before it holds any message row. EF orders the statements of a batch by table, so it would lock message rows first, and a take and a commit could wait for each other. In the same 40-second SQL Server stress, EF's batch had 74 deadlocks, every victim a take; the store's own SQL had none ([COMMIT-SQL.md, E9](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/COMMIT-SQL.md#e9-on-sql-server-the-owned-in-batch-fence)). Partitions are always locked in the order of their ids.

### Why the commit is not EF

The commit builds its SQL from the EF model (`RowGroups.cs`), with one statement for all rows of one kind. The same commit with EF, the fence first and the rows checked, was measured on 26 December 2026. It saved runs with 1,500 characters of state, one message in, one message out and one journal row each, with 8 partitions at once, on 4 cores that the host and the database shared. Runs saved per second:

| Database | 1 run per commit, own SQL | EF | 32 runs per commit, own SQL | EF |
|---|---|---|---|---|
| PostgreSQL | 1,045 | 888 | 14,025 | 6,345 |
| MySQL | 525 | 466 | 3,886 | 2,533 |
| SQL Server | 469 | 509 | 2,885 | 2,770 |

On SQL Server both are equally fast; it has the own SQL so that every database commits in the same way. EF used 2 to 3 times the CPU of the host per run with 32 runs per commit. It also needs at least 6 round trips per commit instead of 3: the fence, the last journal numbers and the messages each need their own. A start on PostgreSQL may take 17 round trips, and takes 17 with the own SQL.

## The node's heartbeat

A process renews its lease with one heartbeat, at least three times per lease and at most half the membership window
apart, since the same write carries membership's `seen_at` (today every second: a 10-second lease and a 3-second
window), whether its partitions are busy or idle. Every host of a Worker owns its node's heartbeat: the built-in runtime's node loop, the fixed host and the
simulation's node. It runs on its own cadence, never behind a balancing round's moves,
and hands the Worker its answer with the monotonic time just before it was sent. The heartbeat is one statement or
transaction: it sets its node record's `seen_at` to database time and `lease_until` to database
time plus the lease, and reads back the partitions whose `owner` is this process, with their epochs. That read writes
nothing. The membership reads that balancing needs (the live-node count, the free partitions) run after that statement
or transaction, outside any transaction holding a node record, so a heartbeat never reads another node record while
it holds its own. The Worker stands down every partition it held at the epoch it held when it sent the heartbeat that is
missing from the answer or at another epoch, as a refused fence makes it stand down; a partition it took after sending
that heartbeat is judged by the next one. The answer is also reconciled the other way: a partition it lists as this
process's, at an epoch the Worker does not hold, and with no take of it in flight between the heartbeat's send and its
answer, is released at that epoch (or taken back) before the next heartbeat, so a release or retake whose
answer was lost cannot leave a row owned by a live process that does not work it; a release that fails is retried at
the next heartbeat. The release side is skipped while a retake is in progress, since the answer may
list its new epochs before the Worker knows them. A host with several Workers (a fixed host with one per partition) divides the
answer: each Worker judges only the partitions it holds, and the release side applies only to listed partitions that
no Worker of the host holds or is taking. An answer is judged only within the Worker generation it was sent in: a Worker that reset
between a heartbeat's send and its answer discards that answer on both sides, so its own retake after a
reset is never released or stood down by an answer from before them. When the Worker stands a partition down, it drops that partition's memory and work, and a later take may claim it
again at a new epoch.

**Lock order.** A take first reads the node records of the owners it may take from, with a plain read that holds
nothing afterwards (never a locking read or a subquery inside the update, which MySQL makes locking at REPEATABLE READ); then it writes
its own node record; then it locks the partition rows in ascending id. A heartbeat writes its own node record, then
reads partition rows. A commit locks only partition rows, in ascending id. The take's transaction runs at read committed on every relational engine, whatever
the store's configured isolation, so the read's shared locks, where the engine takes them, end with the statement (MySQL
already sets this as the take's own level). With this order no cycle forms, including
under SQL Server without RCSI, where a plain read takes shared locks: a take reads while it holds no lock; a take or
heartbeat that holds its own node record then waits only for partition rows, and whoever holds those never waits for
another process's node record.

The heartbeat takes over both jobs of the former per-partition renewal, an empty fenced commit per idle partition: it
renews the lease, now once for the whole set, and it tells the owner that a partition was taken from it. A commit no
longer renews anything. An idle owner learns of a lost partition at its next heartbeat; a busy one also learns at its
next refused commit. A heartbeat late by more than the lease leaves the process past its local guard: it stands every
partition down, and its next successful heartbeat and takes start again. On MongoDB a single-document heartbeat needs
no transaction; a take's write to the taker's node document can conflict with that process's concurrent heartbeat,
and the transient conflict is retried.

**Liveness follows the Worker's passes.** A host renews its node record only while each of its Workers that holds a partition has
completed a pass within the last lease; a Worker that has never held a partition, or gave its partitions up by release, is live
and does not hold the heartbeat back, so a fresh node heartbeats and takes. A Worker that stood down because its guard
expired keeps the partitions it stood down as **pending**: they count as held for this gate, the heartbeat
reconciliation never releases them, and the Worker retakes them at new epochs, counting a death for each one's
previous-epoch trial messages, as a take from an expired owner does. While its passes do not complete, the gate stays
closed, its node lease expires, and another process's take counts those deaths instead. Either way the trial messages
of a partition lost to a guard expiry are counted, with no wait that depends on the network's timing. The number of
ready turns alone never closes the gate: a pass ends its turns after a quarter of the lease and commits them, and it
gives the same share to the commits of its flush when the store refuses the batch and they are made one by one. A
single turn that outlasts the lease still closes the gate, and so does another step of the pass that does: one
commit, its reads, or the publications of kept events.

A pending partition moves only through that retake: a gain or set take that includes a pending partition is its
retake, and counts the death. The pending entry ends when its retake lands, when the retake is refused, or when a
heartbeat answer lists the partition at another owner or epoch (a forced take, or another process's take after the
lease expired). A retake whose answer is lost is judged by the next answer, as any retake is. A pending partition the
host gives up also moves only through its counting retake, and is then released at the epoch the retake returned. On a
hand-over it stays pending, marked given up, until the next answer's retake. On a full release (dispose) the counting
retake runs at once; a partition that cannot be retaken then stays pending and given up, and the host keeps passing
that Worker until its pending set is empty (owner card, 20 November). In the coordinator's reading of that card, a
refused retake means another owner holds the partition, so the pending entry ends, as above, and nothing is released;
a retake that fails, or whose answer is lost, leaves the partition pending and given up. This holds while the process
lives. A dispose does not wait for it, and if the process ends with a partition still pending, the node lease lapses
and the next taker counts the deaths (NL-6). The order within a Worker is fixed: a pass completes without the pending
partitions, then the heartbeat, then the retake, so the retake is never a precondition of the pass. The host therefore
keeps passing a Worker whose only partitions are pending.
A Worker whose pass does not complete, because a commit, poll or load hangs (a dead
connection), stops the renewal: the lease expires, another process takes the partitions, and the takeover counts the
death the trial protocol needs, as the per-partition beat did, since that beat ran inside the same pass. A host that
withholds its heartbeat also takes nothing: the gate closes every take, the Worker's gains, its retakes after a reset and
the runtime's activations, so takes cannot renew a wedged host's lease. Every host wakes each Worker for a pass at least once per poll interval (today
every second), and passes run on their own loop, apart from the balancing round, so a long round of moves never holds
passes back beyond the lease. A heartbeat statement carries a timeout of a third of the lease. A take's plain read of the owners' node records and
its own-record write together carry one timeout of a third of the lease, as one command or under one deadline, and the
take's `lease_until` is the time taken in that write, so the bound does not depend on where in a statement the
engine reads its clock. PostgreSQL's statement timeout
and MongoDB's `maxTimeMS` enforce it on the server; on SQL Server (attention) and MySQL (`KILL CONNECTION`) the client's
timer sends the cancel, so there the bound assumes the client's timer runs, and K4 qualifies it. Under that assumption
a heartbeat or take sent just before the gate closes renews within that time or not at all: the lease expires within two and a third leases
of the last completed pass, and the takeover follows within one lock bound (below) and one balancing round after that.

A commit that stalls on a live connection holds its partition row locks until its transaction ends, and a take waits on
them whatever the lease says (as it did under the per-partition lease). Two bounds keep that wait finite. The store
rolls back instead of sending COMMIT when the monotonic time since its batch was sent has passed the lease, the guard's
deadline checked at the commit step, on every engine; this covers a client that pauses between the batch's answer and
COMMIT. The server bounds a holder whose client is gone or silent: PostgreSQL's `idle_in_transaction_session_timeout`,
which the store sets to the lease in the first round trip of each transaction, and statement timeout, MongoDB's
`transactionLifetimeLimitSeconds`, MySQL's `wait_timeout`, and on SQL Server the end of the dead client's session by
connection keepalive. MySQL support requires that idle limit: the store sets it on its own session, to the lease in
whole seconds and at least one, before the transaction takes its first lock. The limit does not reach an application
that uses the same connection string: the store opens those sessions in a connection pool of its own, which has the same
maximum size as the application's pool and counts separately against the server's `max_connections`. On a connection
that the host opened itself, or whose password it can no longer read, the store reads the session's limits first and
puts them back afterwards. A take waits at most its own lock timeout (`LOCK_TIMEOUT`, `innodb_lock_wait_timeout`,
PostgreSQL's `lock_timeout`), no longer than the lease and set for the take alone: after it, the pooled connection's
lock timeout reads back at the engine's default; past it the take fails as a transient error, its transaction is rolled
back, and it is retried at the next balancing round. A client that is stuck and never resumes, while its connection
stays open, is ended by its host's watchdog: when an owner-path store call (commit, take, poll, load or heartbeat) has
outlasted twice the lease, the watchdog first closes that call's connection from another thread, which closes the socket
and makes the server roll the transaction back. A driver can fail to return even then: Npgsql waits without a limit for
the answer to its cancel request while the server is silent. So when the call is still in flight a grace of a third of
the lease after the close, the watchdog leaves it behind: the Worker gets an unknown outcome, drops what it had in
memory and must take its partitions again at a new epoch. A commit that was already on its way lands before that take,
which then reads it, or its old epoch refuses it. A host therefore outlives a silent database, and writes and answers
nothing until it owns partitions again. When the caller still has not gone on six leases later, the call blocks its
thread, and the watchdog ends the process. That can wait so long because the lease of the host has expired by then, and
a busy host may be slow to go on. The watchdog looks every third of a lease, so it closes a stuck call between 2 and 2⅓
leases after the call was sent, and leaves it behind ⅓ to ⅔ of a lease after that close: about 3 leases after the send
in the worst case. In the Embedded profile, where the host process is the application, the end of the process is the
application's policy. A batch's command timeout is at most the lease. This is the bound on SQL Server, where
`LOCK_TIMEOUT` cancels only the waiting take and keepalive detects only a dead peer. K4 qualifies these bounds on each
provider, including the server-side heartbeat timeout and a stuck holder on a live connection. With one Worker per node
(D1), that Worker is the node's. A fixed host with a Worker per partition stops renewing when any of its Workers is
wedged, and so gives up all its partitions.

A turn whose body loops runs off the pass, so passes keep completing; that was so under the per-partition beat too, and
it is not a lease matter. The operator's forced take ([observability](observability.md)) or a model-level turn timeout
moves such work.

### MySQL connection requirements

Prefer a connection string targeting one MySQL server. The store reads the credentials before opening the connection.
If the host supplies an already open password-authenticated connection, it must have opened it with
`Persist Security Info=true`. Otherwise Connector/NET hides the password and the store cannot open the separate
session it needs to end a stalled transaction on time. That setting leaves credentials readable. Keep the connection
string out of logs. The store restores the original idle and lock limits on a surviving host session. If restoring
those limits fails, it closes the affected connection and clears its pool to prevent the next borrower inheriting
the short limits. The host should be prepared to reopen the connection. A cleanup failure does not undo a commit.

When the store waits for its own pooled connection, caller cancellation or lease expiry ends the wait for the caller.
The driver can finish opening the connection later. The store disposes that checkout without starting a transaction.
The driver may still use resources until its connection timeout, so configure a finite timeout.

Budget for both pools per process and distinct connection string. For example, with `Maximum Pool Size=100`, the
application and the store can together hold 200 connections. Multiply by the number of processes and allow additional
capacity for concurrent unpooled cancellations, administration and other clients. Check this total against
`max_connections` before rollout. If the server is full, cancellation may have to wait for a free connection.

Cancellation has to reach the server that owns the transaction. Only direct, single-server connections have been
qualified here. Proxies and multi-host connection strings require separate verification.

## Partition groups

A database may have up to four groups of 64 extra partitions behind the ordinary ones (`PartitionGroups`). A group belongs to one
[workload class](../workload-classes.md): a kind of work, such as batches, that gets owners of its own so that other work never waits
for it. A host adds the groups of its classes when it starts.

- **The address of existing work never changes.** Events, schedules and names that a caller chose are hashed over the ordinary
  partitions, whose number is in the reference issuer's row. So a group only adds rows, at the end, and no start goes there by hash.
- **A start goes to a group because the host says so.** A start asks `SelectStartGroup` before it gets its partition, and
  everything that it starts itself follows it. A run that may never be saved needs no partition and stays with the ordinary owners.
  The address of a scheduled start follows from its occurrence and its group, and another group would start it a second time. So the
  Runtime stores the group with the occurrence when it accepts it, and every host delivers it there.
- **The name of a node tells which group it serves**: it ends with `-group-1` to `-group-4`. Every host can read that from the node
  records that it reads anyway. The nodes of a group share only its partitions, and the other nodes share the ordinary ones.
- **Work in a group is never left behind.** When a group has had no live node for one lease, the ordinary nodes share its
  partitions too. They give them back as soon as a node of the group appears; one that is busy at that moment follows in a later
  balancing round. So an operator can stop a class's hosts while work waits there: the other hosts finish it, and until then that
  work and theirs compete again.
- **A mistake costs speed, not correctness.** The fence of a partition decides who may write, whoever takes it.

Every host on a server database keeps room for the groups, so it also takes over a group that was added after it started. A host of a
release from before groups doesn't start on a database that has one, and ignores the group when it already runs. So every
host needs a release with workload classes before the first class is set up. A release that knows groups but doesn't store the group
of a scheduled start isn't enough: its hosts look for that start in the ordinary partitions, and would start the workflow a second
time. Elsa never removes a group, so there is no way back to an older release after that.

## What the fence transaction also does

The fence transaction also marks newly polled messages `seen` at the current epoch before they are delivered. Polling itself is a read. A poll result is not evidence that the owner still owns the partition, and reading a message does not authorize its execution. The fenced mark establishes that this generation saw it; trial markers then identify the work whose repeated owner losses count toward poison handling.

The message marks are writes protected by the fence, rather than fields in the partition row. After a takeover, the higher epoch lets the new owner discover messages seen by its predecessor.

## Why the check costs a round trip

The provider must learn that its conditional write succeeded before it authorizes a commit. Sending an unconditional `COMMIT` blindly after an update that matched zero rows would still commit the other writes.

The fence is the first statement of the commit's one command, on every database, and its affected-row count is read before `COMMIT`. A simple PostgreSQL checkpoint takes two round trips: the command and the commit.

This is a measured checkpoint shape, not a universal count for every provider or operation. Transaction setup, polling, loading, sent messages, parameter limits and exceptional paths can add work. SQLite counts calls into its engine rather than network round trips. The provider must preserve the atomic fence contract even when its wire protocol groups commands differently.

## Side effects

The fence decides which commit lands. It does not reach the systems an activity talks to. An HTTP request sent, an
email handed to a mail server or a message put on a broker before the turn's commit stays sent when that commit is
refused, and the replacement owner, the redelivery or the replayed burst sends it again. Side effects therefore run
**at least once**, in every persistence mode. Durable mode narrows the window by committing an External activity's
attempt before it runs; no mode closes it, and the engine makes no exactly-once claim for anything outside its store.

What the engine gives instead is a **stable effect key** per activity attempt, derived from committed facts only, in
the shape the owner decided on 16 November: `{instance origin}/{node}/{iteration path}/{attempt}`. The
[legacy EffectKey.For](../../engine/tests/SampleActors/EffectKey.cs) uses the instance's id and
creation for its origin. The key is independent of partitions and positions. The node is the activity's stable id in
the definition. The iteration path
is the iteration numbers of the repeating scopes that enclose the activation (a loop index, a loop pass, a flowchart
round, the merge and source a flowchart token passed, a flowchart join's firing ordinal in its round, a statechart
visit serial, a retry generation), root first, each taken from the enclosing activity's committed state. The attempt is
0, or 1 for an activity whose attempt Durable mode commits before it runs; it takes no other value. One logical
activation re-derives one key on whichever owner replays it; two activations of one activity never share one; a retry
is a new generation in the path, so a new key. What a replayed activation carries as content may differ from its first
sending; the key says they are one activation, and the receiver keeps the first.

The frame number of the activation is deliberately absent (the owner's reason): in Balanced and Ephemeral mode a
replayed burst mints its frame numbers from the committed state in agenda order, and a replay over a longer inbox (a
timer that became due meanwhile) orders the agenda differently, so a frame number can land on another activity, or on
another iteration of the same one. A key that named the frame would then name two different effects, and a receiver
that deduplicates by it would drop a genuine effect as a repeat. The iteration path does not move with the agenda, and
no extra commit is paid for it. The activity hands the key to the receiver where the receiver looks for a repeat: the
built-in HTTP activity sends it as the `Idempotency-Key` header, the email activity as the local part of the
`Message-ID`. **Deduplication is the receiving side's job**, and conditional: a receiver that keeps the keys it has seen
drops the repeat, one that does not sees the effect twice. The engine records no key and drops no repeat. It does tell a
background activity and a job handler [how many earlier attempts were lost](job-workers.md#an-attempt-that-is-lost). The
prototype's simulation (NATIVE.md, N7) checks that an outbound effect carries its key, that a resend after a lost turn
result or a takeover carries the same key, that one key belongs to one activation, and that a key never leaves in two
turns that both landed; a resend's content is not compared, since the receiver keeps the first. Its smoke replays one
committed state over a shorter and a longer inbox and asserts the same; five mutations (`UnstableEffectKey`,
`NodelessEffectKey`, `PathlessEffectKey`, `TurnLocalJoinOrdinal` and `FreshTurnSwapsLoopKeys`) show the checks bite.

## Alternatives considered

| Alternative | Why the engine does not use it as the ownership fence |
|---|---|
| Lease only | It cannot stop a paused owner or a delayed write after a replacement takes over. |
| External lock service | A lock does not itself fence writes in the data store. A separate service also adds an operational dependency and a failure boundary between lock ownership and the commit. |
| Optimistic concurrency on every instance | Revision guards are useful and retained, but they do not give the partition one authority boundary for its inbox, journal and batched writes. Using them as the ownership mechanism spreads that coordination across the rows. |
| Database locks held on a connection | A lock held across workflow waits ties ownership to a long-lived connection. Connection loss releases it while old work or effects may continue. It also restricts hosting and store implementations. Short transaction locks are still used for the fence. |
| STONITH: kill or power off the old owner | Confirmed infrastructure fencing can be useful operationally, but the engine must also work embedded and through pluggable runtimes without authority to power off their hosts. It cannot assume that an old process was killed. |
| A consensus log as the engine's store | It could order ownership and work, but introduces another replicated log or a different storage architecture. The chosen store already provides the atomic transaction and conditional row update needed here. A log also would not make external effects exactly once. |

## Costs and limits

The partition row serializes commits within its partition. Batching amortizes that cost across instances; additional partitions provide parallel ownership scopes. A hot partition still has one writer, and long transactions or large flushes increase contention and takeover delay.

Idle ownership costs one node-record update per heartbeat per process, whatever its number of partitions. A reset throws away caches and uncommitted work and requires recovery reads. Conservative leases and clocks can cost availability; a slow or failed owner can leave work waiting until another take succeeds.

The protocol depends on atomic rollback, reliable affected-row checks and read isolation supplied by each provider. The fence protects durable changes in that store. It does not cancel packets already sent to another system, make external effects exactly once, or establish ordering across different partitions.

## Acceptance cases (node lease)

Each runs first in the prototype, on the in-memory store and the simulation, then on the prototype's EF stores and
MongoDB (K1b), and on the providers (K4). Process P owns partitions {a, b, c}; Q is another process.

| Case | Scenario | Pass when | Milestone |
|---|---|---|---|
| NL-1 | **Idle cost.** Four idle processes at 1,024 partitions on PostgreSQL for 120 seconds, as K1's `x setidle` | One node-record update per heartbeat per process, and the WAL an hour reported against K1's 161 MB with the workload and units stated | K1b |
| NL-2 | **A paused owner.** P pauses past its lease; Q takes a, b and c; P resumes with a flush of a turn and seen marks over all three, then sends its heartbeat | The flush is refused whole; P's heartbeat answer lists none of the three, and P stands all three down; Q's journals have no hole and no stranded seen or trial mark; one death is counted per trial message of P's epoch. Mutation: the take ignores the owner's node lease and takes from a live process, so a live owner's partitions move (an invariant: no take from a live process except a release or a forced take) | K1b, K4 |
| NL-3 | **One partition moved from a live owner.** A test seam performs an operator's forced take of b to Q while P renews | P's next heartbeat answer omits b; P stands b down within one heartbeat and keeps a and c at their epochs. Mutation: the heartbeat ignores its ownership answer, so P keeps polling and executing b until a commit is refused (an invariant: a process stands down a partition taken from it within one heartbeat) | K1b, K4 |
| NL-4 | **A renewal racing a take.** P's lease expires; Q's set take reads P's node record as expired and is held before its commit while P's heartbeat commits; then Q's take commits, taking a and b and leaving c | a and b are Q's at new epochs and P stands them down; c stays P's at its epoch, and P's commits to c land | K1b, K4 |
| NL-5 | **A flush of seen marks only.** P's batch with no journal rows over a and b is on the wire when Q's take of b lands (after P's lease expired, or by a forced take); the batch then tries to land, on every store, MongoDB included | Refused whole; no seen or trial mark of P's epoch is written in a or b. Mutation: the fence of a batch with no journal rows is a plain read (on MongoDB, the partition document is not written), so P's stale marks land in b (M1) | K1b, K4 |
| NL-6 | **A restart under the same host.** P's process restarts as P′ (a new process name) while P's node lease is still live; P′ tries to take a | P′'s take of a is refused until P's node lease expires; then a, b and c move at new epochs, each counting a death for P's trial messages. Mutation: `StableNodeName` (a restarted process keeps its predecessor's name), so P′ retakes a at once as the recorded owner with no death and inherits b and c | K1b |
| NL-7 | **A take renews its taker.** Q, with a lease near expiry, takes a | Q's node record is renewed in the take's transaction. If the take's reply arrives before its own send time plus the lease, Q's guard deadline becomes the later of its current deadline and that send time plus the lease; it never moves earlier. A reply after its send time plus the lease restarts nothing: a newer heartbeat's later deadline stands, and with no live deadline Q stays latched expired and stands down as [LEASE.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/LEASE.md) requires. Schedules: a take sent at 0 with its reply at 11 while a heartbeat set the deadline to 15 leaves 15; the same reply with no newer heartbeat leaves Q expired. A heartbeat answer read before the take does not stand a down | K1b, K4 |
| NL-8 | **A lost release or retake.** P releases b and the release's answer is lost (the store call fails after or before it lands), or P's retake of b after a reset fails; P stays live. A third run: P resets and retakes its set while a heartbeat sent before the reset, and one sent during the retake, are answered. A fourth run: a fixed host with a Worker per partition holds a and b in two Workers, and one heartbeat answer lists both | Within one heartbeat b is free, or held and worked by P at its epoch; no row stays P's while P does not work it. In the third run no retaken partition is released or stood down by either answer, and every retaken row stays owned by P at its new epoch. In the fourth run both a and b stay owned and neither Worker releases the other's partition. Mutations `KeepUnheldRows` (the answer is reconciled one way only, and b stays P's while P lives) and `ReleaseDuringTake` (the release side ignores takes in flight and the generation, and frees P's retaken rows) | K1b, K4 |
| NL-9 | **Take, heartbeat and commit together.** One process's gain take, its heartbeat and its commit overlap with another process's take of overlapping partitions, on SQL Server with RCSI off and with RCSI, MySQL and PostgreSQL | No deadlock; every outcome is a landed or refused statement. A second run has two processes, both past their leases, whose set takes cover each other's partitions. Mutation: the take holds the other owners' node records that it reads until it ends, so two takes that each cover the other's partitions wait for each other's record, and the database ends one of them as a deadlock | K1b (prototype engines), K4 |
| NL-10 | **A late heartbeat, and a wedged Worker.** P's heartbeat is delayed past its lease while P holds work. A second run: P's commit hangs (a store call that never answers) while its host keeps running and a third node R dies | First run: P's guard expires and P starts no new turn or job body; P stands every partition down and keeps them pending; its next completed pass and heartbeat restart, and it retakes the pending partitions at new epochs, counting a death for each one's previous-epoch trial messages. A pending partition P gives up, on a hand-over or a dispose, is released only at the epoch its counting retake returned. Second run: P's host sends no heartbeat later than one lease after the last completed pass and takes none of R's partitions; when P's guard expires and its Worker resets, its stood-down partitions stay pending, no answer releases them, and while its commit hangs P completes no pass and sends no heartbeat; a heartbeat sent just before that lands within its timeout (a third of the lease) or not at all, so the last renewal lands within one and a third leases of the pass; P's node lease expires within two and a third leases of P's last pass, and Q takes P's and R's partitions within one lock bound and one balancing round after that, P's stalled commit rolling back at its batch's command timeout, its commit-step deadline or the server bound, or, if P's client never resumes, when P's watchdog closes the stuck connection at twice the lease (the server bounds on the providers at K4), and counts a death for P's trial messages. Mutations: the host renews regardless of the Worker's passes, and P keeps its partitions while wedged; a take renews a wedged host's lease, so P keeps them through its gains; and the Worker releases or retakes its pending partitions without counting deaths, through the reconciliation, an ordinary gain or set take, or a give-up, so their trial messages go uncounted. Replaces the `--lease-check` witnesses whose renewal was a commit | K1b |

## Contract and evidence

The [design sketch](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md#the-commit) defines the commit and ownership protocol. The prototype's [DESIGN.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/DESIGN.md), [lost-answer analysis](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/FINDINGS.md#3-mutation-check), [engine notes](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/ENGINES.md#e9-sql-server-fence-in-the-batch-merged-kernel-the-take-deadlocks-with-a-stale-commit-run-fixed-in-round-4-the-checked-fence-closed-by-round-5-b-the-owned-in-batch-fence-is-the-default-again) and [local lease guard](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/LEASE.md) separate implementation evidence from this approved architecture. The prototype uses the node lease. A take or timely heartbeat extends the local guard. A commit locks the fenced rows
without renewing the lease. The runtime contract in `Seam.cs` ties continued renewal to completed passes.
