# Fairness, quotas and backpressure

> **Approved design, with conditions.** Gate 2 granted design approval on 18 November 2026 at
> `addffea7c850063d1ebe710b07866ff1640a93cb` ([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-6990560103)). The implementation evidence is owed at K1 to K12,
> and the [gate 2 conditions](../program-goals/clean-slate-kernel.md#gate-2-conditions) stay open until it lands.
> This page answers design-now question 3 of the
> [design sketch](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md#open-questions).

Partitions share nodes, and the instances of a virtual partition share one owner, one poll and one committer. One
tenant's burst can therefore delay every other tenant whose instances hash to the same virtual partitions or run on the
same node. This page proposes four mechanisms, each at the layer that owns the resource it protects:

| Mechanism | Layer | Protects | Release 1 |
|---|---|---|---|
| Admission at the edge: per-tenant rates, per-host limits | 2, ingress | Every partition, from work that enters from outside | Yes |
| An ingress threshold on due inbox depth per virtual partition | 2 | Queueing delay inside one virtual partition, from outside work | Yes |
| Fair turn selection and a turn budget per pass | 2, with a hint to 1 | The node's passes, and tenants inside one pass | Yes |
| Credits between instances, and caps on sends per turn | 3, with an engine guard | Inbox growth that turns cause | Caps yes; credits with ETL |

Terms used here: a **pass** is one call of `IScopeActivation.RunAsync` (layer 1 calls it, layer 2 runs it); a **turn** is
one instance handling its deliverable messages; **due depth** is the number of unfinished messages of a virtual partition
whose due time has passed. Future timers do not count towards due depth.

## What the prototype does today

Built, in `prototypes/kernel-model` at main `433c79341`, with the rows K1 changed (range ownership, slices 5 to 8) as of main `36bc9860a`:

| Behaviour | Where | Effect on fairness |
|---|---|---|
| One worker per node owns the node's set of virtual partitions (K1 D1); its poll reads at most `PollLimit` (500) rows of the whole set in `seq` order | `DurableHost.ForNode`, `Worker.PollAsync`, the [poll query](storage-model.md#poll-query-and-indexes) | First in, first out across all senders of every partition the node holds. A burst ahead of another tenant's message fills the poll window first, in any partition of the set. A full poll that read something new is read on at the next pass (K1 slice 5b). |
| A pass gives every ready instance of the node's set one turn, in ordinal id order | `Worker.RunAsync` (`ReadyForTurns(...).Order(StringComparer.Ordinal)`) | No instance takes two turns before another ready instance takes one, across the set. A pass has no turn budget, so its length grows with the ready set. The runtime suite's case "fairness: a hot partition does not hold back the rest of the node's set" checks it. |
| A turn takes the instance's contiguous deliverable messages | `Worker.Deliverable` | A deep inbox costs fewer turns. A generation-tracked parent takes each child completion alone (`WorkflowInstance.SingleMessage`). |
| A flush writes at most `MaxBatch` (500) instance commits, over every partition of the set it touches, under one k-row fence | `Worker.FlushAsync` | Bounds one transaction; the remainder waits for the next pass. |
| At most `MaxInstances` idle instances stay in memory | `InstanceCache.Evict`, called by `Worker.Evict`, FINDINGS section 19, invariant 21 | Bounds owner memory. The default is unbounded. |
| One loop per node calls the passes of its scopes one after another, in scope order; the node's host runs one worker pass per round for all of them | `RuntimeNode.LoopAsync`, `DurableHost` (the one-pass rule) | Every scope of the node waits on the same pass, so a long pass delays the whole set. |
| A node holds its fair share of partitions, by node count, moving the fewest | `PartitionRuntime.BalanceAsync`, `Balancer.Plan` | Balances partitions, not load. A node's set may be scattered. |
| A poison trial stops every other turn in the process | `TrialGate`, FINDINGS F11 | A deliberate, rare fairness cost. Under one worker per node it holds back every partition of the set (K1 slice 5b). |
| The ETL spike keeps at most 8 children outstanding per coordinator | `models/Etl/EtlModel.cs`, [ETL.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/models/Etl/ETL.md) | The one credit protocol on the engine; measured locally, below. |

Not built in the prototype's layers 1 and 2: a tenant field (the prototype's `InstanceRow` and `Message` have none),
admission at ingress, a bound on a virtual partition's inbox, a pass budget, a pressure signal or a cap on sends per
turn. No inbox is bounded. No fairness measurement exists. Everything
in the sections below is **proposed and unverified** unless it cites a run.

## Where the delay comes from

1. **Ingress.** Anyone may add a message (`IWorkerStore.AddAsync`). Nothing limits how many starts, commands or outside
   publishes a tenant inserts.
2. **Turns.** A turn may send or start any number of messages in its commit. A parent's children report back into one
   inbox. [Large fan-out](large-fan-out.md) covers that case.
3. **Outside publishes.** One publish takes one admission, and then adds one message per matching wait, into whichever
   virtual partitions those waits live in, whatever their depth. Admission does not cover that fan-out; the number of
   matching waits bounds it. Proposed (fifth review R5-M2): the publish is first one engine-issued publish ticket in
   the virtual partition its digest places ([observability](observability.md#recover)), which the partition
   high-water rule covers like a keyed command. The fan-out itself is a paged match step, at most `P_page` waits per
   step, each step a bounded commit under its own deadline, so a broadcast to any number of waits is never refused
   and never one long step.
4. **The poll window.** A virtual partition's due rows are read in `seq` order. A message behind 10,000 rows of another
   tenant waits for 20 polls of 500.
5. **The node loop.** Passes run one after another. A scope with 5,000 ready instances holds the loop for 5,000 turns.

Virtual partitions dilute a burst of keyed starts: 100,000 caller keys spread by hash over 1,024 virtual partitions put
about 98 in each (the placement check's spread at 1,024 was 68 to 129 per virtual partition for 100,000 names,
PARTITIONS.md). Unkeyed starts are placed inline, in virtual partitions of the node that received them, so they spread
only as widely as the traffic spreads over nodes. Either way the node still has to run all of them, so the quiet
tenant's wait is the time its node needs to drain the burst. Only admission limits that; the other mechanisms bound the
tail.

## Admission at the edge

**Contract (proposed).** Every message that enters from outside the engine passes an admission decision before its row
is written: API and HTTP starts, keyed commands, outside event publishes, and ingress adapters (brokers, webhooks,
schedule sources). Messages that turns send, timers, job results and child completions are already owed and are never
refused. Control commands and operator actions have their own rule, below.

```csharp
public interface IAdmission                                // layer 2, the ingress side of the delivery seam
{
    AdmissionDecision Admit(AdmissionRequest request);     // synchronous, in memory: no database call
}

public sealed record AdmissionRequest(BoundScope Scope, AdmissionKind Kind, InstanceRef? Target, string? Definition);
public enum AdmissionKind { Start, Command, Publish }
public sealed record AdmissionDecision(bool Admitted, RefusalReason? Reason = null, TimeSpan? RetryAfter = null);
public enum RefusalReason { RateLimited, NodeBusy, InboxFull }   // HTTP 429, 503, 503
```

`Scope` is the bound persistence scope from ADR 0097's binder, the only source of the tenant
([tenancy](tenancy.md#where-the-tenant-comes-from)). `Target` is the instance a keyed start or command addresses, by
its tenant-qualified id. Its virtual partition is read from the id inside layer 2;
the contract itself names no partition, so layer 3 and the public API stay host-neutral. A start without a caller key
has no target yet. Inline execution places it in a virtual partition the receiving node owns; placement picks one below
the high-water mark, and admission refuses the start only when every one of the node's virtual partitions is above it.
An inline Ephemeral start that writes no row passes the tenant rate check, and the start brake of the host that would run it.

**The limits (proposed):**

| Limit | Scope | State | Exact or approximate |
|---|---|---|---|
| Tenant rate: a token bucket per tenant and `AdmissionKind` (rate, burst) | Per host; the owners of a host share it | In memory | Exact per host. The cluster admits this rate once per host, so every host adds capacity |
| Admissions in flight | Per host; the owners of a host share it | In memory | Exact |
| Due depth of the target's virtual partition | Per virtual partition | The pressure list, below | Approximate by up to one refresh interval of arrivals (plus one heartbeat interval under the node lease amendment) |
| Wait of a new start: the stored starts that wait for a host's owners, divided by the starts those owners begin in a second ([below](#a-bound-on-the-wait-of-a-start)) | Per host; other hosts read it from the store | In memory, and in the owner's node row at each node heartbeat | An estimate ([below](#a-bound-on-the-wait-of-a-start)); what other hosts accepted is up to one heartbeat old, and what other hosts see up to two |

Background jobs are limited in a different way: a host runs a number of jobs at once, a workflow runs a number of jobs at
once over all hosts, and a job beyond them waits. While too many jobs wait, workflows wait before they add another one.
Neither refuses anything. See [what is built](job-workers.md#what-is-built).

**Control commands and operator actions (decision 4).** `Suspend`, `Terminate`, `Delete` and an operator's discard of
parked work shed load, so they are exempt from `InboxFull` and from the tenant rate; a separate operator rate limits
them. `Resume` and an operator's retry of parked work add load, so they obey `InboxFull`.

**Cost.** An admitted request pays nothing extra: every check is in memory. A refused request writes no row, so a client
or adapter retry is harmless; a retry with the same caller key finds the same instance, as today.

**Running-instance quotas** need a count across partitions. Decision 6 (no reads across instances) keeps that off the
turn path, and lists and counts come from read models. A quota read from a projected count per tenant is soft: it can
overshoot by the tenant's admission rate times the projector's lag. A hard quota would need a quota actor per tenant
that every start passes through: one more hop and one more commit per start, and one virtual partition serialising
the tenant's starts. Release 1 has no running-instance quotas (decision 1).

## A bound on inbox growth

The durable inbox is the overflow: rows wait in the table. Owner memory is bounded by `PollLimit` per poll and by
`MaxInstances`, which is unbounded by default; release 1 sets a value. What needs a bound is the due depth per virtual
partition, because it sets the wait at the back of the poll window.

**What is bounded, and where.** The engine bounds what enters from outside, at admission, from a published estimate:
an **ingress threshold**. It gives no hard bound on total depth. Internal arrivals (sends, timers, job results, child
completions) keep landing after ingress is refused, and only the send cap, the ForEach cap and models' credits bound
them. The store never refuses an insert for depth:

- A sent message is part of the sender's fenced commit. Refusing it would roll back the sender's whole batch, other
  instances' turns included, or split the commit into pieces, which the extensibility principle forbids.
- Two instances with full inboxes that send to each other would deadlock.
- The inbox alone says what is owed. A refused completion or job result would lose work.

**Kept rows of a parked instance.** Arrivals that a parked instance consumes become done rows kept for its recovery
([observability](observability.md#what-park-keeps)). While parked they are outside due depth and add no poll delay;
their growth is storage, which ends when the Park is resolved. Recovery restores them page by page. A page waits while
the previous page's last restored row is not yet handed off to the model and while the instance is suspended, and a
page restores at most `P_page` less the restored rows not yet handed off (fifth review R5-M3). A poll's `Seen` mark
alone no longer counts. The drain admits a page only while the restored rows the current owner has not handed off
number fewer than `P_page` and their bytes stay under `B_credit` = 4 MiB (proposed), and with none pending a page
always restores its first row. So at all times, across any number of takeovers, the drain's restored rows not `Done`, other than ticket kinds (job, meet and publish), which are engine work, are at most `P_page`
plus the rows its model holds or has held and not since consumed, and their bytes at most `B_credit` plus those held
rows' bytes plus one row larger than `B_credit` restored alone ([observability](observability.md#resolving-a-park-a-bounded-drain)).
The gate does not wait on this threshold, because a recover drain's own withheld arrivals count in the backlog and
would hold it above the high water mark for good.

**The estimate (proposed).** The owner of a virtual partition knows its due depth exactly while its last poll came back
short: every due row is then in its memory. While polls come back full, it samples a capped count once per sample
interval:

```sql
SELECT count(*) FROM (
  SELECT 1 FROM message
  WHERE partition = :p AND done = false AND due <= :now
  LIMIT :highWater + 1) AS behind;
```

One query per behind virtual partition per sample interval. On today's indexes the scan is not bounded by
`highWater + 1`: the EF index is `(Partition, Seq)` and MongoDB's poll index is `(partition, done, seq, _id)`, so the
`done` and `due` filters apply to the rows scanned. The scan also reads done rows that wait for their sweep (EF) and
future timers (both) in the partition. Proposed: an index on `(partition, done, due)`, partial on `done = false` where
the engine supports it (PostgreSQL, SQLite, SQL Server's filtered index, MongoDB's `partialFilterExpression`); MySQL
takes the full index. With it the count reads at most `highWater + 1` qualifying entries. The physical scan can still
pass index entries of dead row versions that cleanup has not removed yet (PostgreSQL B-tree), so its cost is bounded
only after cleanup. The index costs one more entry written for every message insert. On PostgreSQL, indexing `done`
also means a `done = true` update is no longer HOT, so it writes an entry in every index on the message table; a
delete writes no index entry and leaves dead tuples for vacuum. All of this is unmeasured: the release 1 cost runs
measure the query plan and the scan cost under update and delete churn, with WRITES.md's method.

The K3 in-memory store counts due, undone rows up to the supplied cap under its own clock. The
`--backlog-store-check` fixture covers a timer maturing, a retained Done row, partition isolation, and a stale
owner or position leaving every stored estimate unchanged. The physical index and query plans qualify at K4.

**The pressure list (decision 2).** The owner writes its estimate into a new `backlog` column of the virtual partition's
fence row, with its next commit, which already updates that row, so this adds bytes and no round trip; it adds one
assignment to the owned commit SQL on all four engines ([COMMIT-SQL.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/COMMIT-SQL.md)). Under the node lease amendment (19 November) the
heartbeat no longer writes partition rows, so only commits write the estimate: an owner with work commits at least its
seen marks while messages arrive, and its last commit before the partition falls idle writes the estimate it leaves.
When a sampled estimate crosses the low- or high-water mark and the partition has had no commit for one heartbeat
interval, the owner sends a fenced commit with no journal rows that writes it, so a partition whose commits stall
still publishes its depth within one heartbeat interval; a partition whose estimate stays on one side of the marks
writes nothing. The K3 store accepts an estimate with ordinary writes or in a fence-only commit and returns
a snapshot filtered at the low-water mark. The opt-in K3 Worker samples the capped depth from the in-memory store,
carries a changed estimate on the next ordinary commit, and writes a pressure-only commit after one heartbeat of
inactivity when the sample crosses a mark. A successor starts from the published depth for its new epoch.
`--backlog-worker-check` covers both writes, the high and low crossings, and the same-band no-write case.
The short-poll estimate and the behind-partition sample optimisation qualify with the provider poll path at K4.
Release configuration, refusal policy and the production pressure list stay with K11.
Ingress nodes keep a list of the virtual partitions above the low-water mark. Under the built-in runtime, the heartbeat
already queries the partition rows for free ones (`EfActorOwnershipStore.HeartbeatAsync`), and that query can return the
list as well. Another runtime refreshes it with one query per node per interval:

```sql
SELECT id, backlog FROM partition WHERE backlog >= :lowWater;
```

Admission refuses a start or command whose target virtual partition is above the high-water mark, and admits again
below the low-water mark. For admitted starts and commands the threshold is soft: they can overshoot it by one refresh
interval plus one sample interval of ingress, plus, under the node lease amendment, one heartbeat interval. The fan-out of an outside publish and all internal arrivals are not
limited by it at all. A provider without a
relational fence row stores the field beside its fence record; MongoDB stores it in the partition document.

The threshold does not see tenants. A quiet tenant whose keyed instances share a virtual partition with a burst is
refused with the bursting tenant: the burst's delay becomes the quiet tenant's refusals. Tenant rates make a burst
smaller and so make this less likely. A per-tenant share of a virtual partition's depth needs a tenant column on
`message`, and stays a later option.

**What a sender sees when an inbox is full:**

| Sender | What it sees |
|---|---|
| API or HTTP caller | A refusal before any row is written: `InboxFull` or `NodeBusy` (HTTP 503), or `RateLimited` (HTTP 429), each with `Retry-After`. A retry, keyed or not, is safe. |
| Ingress adapter (broker, webhook, schedule source) | The same refusal. A broker adapter stops acknowledging and pauses consumption, so the broker keeps the backlog; a schedule source fires late. |
| Outside publisher | Admission against its tenant's rate, and (proposed, fifth review R5-M2) `InboxFull` when its publish ticket's virtual partition is above the high-water mark, before any row is written. The publish's fan-out into waiting instances is never refused: the waits are committed. |
| A turn (`Send`, `Start`, `Publish`) | Its sends always commit with its state. It is bounded where it starts: the cap on sends per turn, the [parallel ForEach cap](large-fan-out.md), and credits. The engine checks the cap when it seals the turn's outcome, so a model cannot catch it; a turn above it fails, and the engine parks the instance as for any turn that throws. The target's lag shows in the depth metric. |
| A termination cascade | Nothing: its terminates and cancels are owed and land, as every internal send does. A cascade page is an engine commit, never a turn. A terminate's cascade to the children and jobs of a large registry is paged: each commit carries at most `P_cascade` = 1,000 entries (proposed) and one `engine.cascade`, under a durable cursor, so every page is bounded, while every turn, model and actor-type alike, keeps the cap as decided ([observability](observability.md#every-park-operation-names-its-park), "A termination cascade is paged and idempotent", fifth review R5-B2). |
| A timer, job result or child completion | Nothing: it is owed and lands. |

## A bound on the wait of a start

**Built.** The ingress threshold bounds a partition at 10,000 messages, far more than a host begins
in a minute. A tenant whose rate is above what its host finishes therefore fills the durable inbox, and every start and
every step of running work waits behind it: 505 expression starts a second against a host that finishes 312 made a quiet
run's first request leave after 38 seconds in the middle and up to 71 (4 cores shared with PostgreSQL, 26 December 2026). The start brake (`StartBrake`)
bounds that wait.

**The measure.** A host counts the stored starts that wait for its owners: one more for each start it commits into a
partition that one of its owners holds, fewer for those an owner begins, and the store's own count at each node
heartbeat, which also knows what other hosts accepted. An owner tells of a start when the commit that began it lands,
so the store's next count, which no longer holds that start, is not lowered by it again (the estimate below names the one
moment when it still is). A start that was tried before
counts on neither side: the store's count leaves it out, and so does the owner. The host measures its pace: the stored starts its owners begin per
second of their own pass time. What an owner tells counts only while starts wait for it, because without them the number
shows how fast starts came. What waits, divided by the pace, is how long a new start would wait. The host is **behind** once that reaches
5 seconds and has caught up at 2 seconds. Fewer than 64 waiting starts never put the brake on; once it is on, only the lower level takes it off. The age of the oldest
waiting message was tried first and rejected: it shows an overload only after the queue has grown for that long.

An owner tells the brake of its work when a commit that began starts lands and when a pass ends. On a host whose
callers leave its owners little processor time, or whose store is slow to answer, that can take many seconds. So the
host is also behind once an owner that starts wait for has told nothing for 5 seconds, counted from when the first of
those starts began to wait.
This is the only rule that holds before a host has a pace.

**What is refused.** Only a start that a caller outside the engine asks for. It is refused as `NodeBusy` with a
`Retry-After` of one second. When every partition belongs to a host that is behind it is refused on arrival, before the
engine calls its database, also when its caller waits for the workflow's answer. Otherwise it is refused once it has its
partition, after the read that looks for an earlier start with the same id. A start that would run in the host's own
memory is refused when that host is behind. It is not moved to another partition,
because the hosts that keep up would then get every start. A caller that repeats a start which was accepted is refused
on arrival the same way, and gets its first answer once there is room.

A start that a timer, a schedule or an event is due for, a child workflow and every message for a running workflow are
taken as before; a triggered start counts as waiting. Everything that a standalone trigger starts is such a start, a
request to a standalone HTTP trigger included: the runtime stored it before it handed it to the engine, so the engine
must not drop it.

**Several hosts.** The owners of one host are judged together: they share its processor, and a caller that one of them
refuses reaches another. Each owner writes the host's wait into its node row (`LagMs`, 0 while the host keeps up) at its
heartbeat when the value changed, and reads which partitions belong to owners with a value above 0. One host writes at
its heartbeat and the other reads at its own, so a host refuses a start for another host that is behind up to two
heartbeats late (3.3 seconds each on PostgreSQL), and takes one again as long after that host caught up. A host that
only receives requests has no heartbeat: it reads the store when a request arrives, at most every 5 seconds, also when
it refuses that request. A partition whose owner died while its host was behind stays closed until another owner takes
it.

**Partition groups.** The owners that a host has for a [partition group](ownership-and-fencing.md#partition-groups) are judged apart
from its other owners, and a start is only refused for the group that it goes to. So a batch that is behind doesn't close the host for
other work. When an ordinary owner takes over a group that nobody serves, the starts that wait there count for that owner, because it
now does that work. Two limits stay common to all groups: the rate of a tenant, and the 256 starts and messages that a host admits at the same moment.

**What an operator sees.** A warning when the host falls behind and an information line when it has caught up, the gauge
`elsa.engine.starts.wait` (milliseconds) and the counter `elsa.engine.starts.braked`, whose `at` says where the start
was refused: `arrival` or `placement`. The gauge is the estimate, also while few starts wait and the brake is off. What belongs to a
partition group has a `workload_class` tag. The log lines say that this host's brake is on; the counter also counts the starts that a host refuses for the partitions
of another host that is behind.

**Limits.** A host has no pace until one of its owners has worked for a second with starts waiting. The first flood
after a process starts therefore gets in until an owner has told of a second of such work, or for 5 seconds when it
tells nothing in that time, and the host then works through what it took. A quiet host keeps the pace it measured last. The two levels are fixed.
Under lasting overload the queue settles between the levels, so every message of running work waits behind it as well,
and a step that takes several messages waits several times (the two quiet runs under Measured show both).
A host judges itself when something happens: a start that it stores, a commit that began starts, a pass that ends, a
heartbeat.

The measure is an estimate. The pace is starts begun per second of everything a pass does, so a pass that mostly runs steps of
other workflows lowers it, and the brake then comes on earlier and goes off later than the host's real pace for starts
would ask. Between
two heartbeats the host keeps its own tally, which misses what it did not store itself: a child workflow's start and a
start that another host accepted are subtracted when they begin but only added at the next count. The store's count at
each heartbeat replaces the tally. A count is taken beside the host's own work, so until the next count it can be off
by what happened around it: a count taken after a commit and before the owner has told of it is lowered by that
commit's starts once more, and a count taken after a start is stored and before the host has added it to its tally
holds that start twice. A commit that lands outside a pass, when an owner hands partitions over, tells of its starts
without the time of that commit.

Two doors are not covered. Requests to standalone HTTP triggers are not held back, because the runtime accepts them
before the engine sees them. And the route that starts a published workflow reads its executable and applies the start
policy before it reaches the engine, so a refused start costs those reads there. A brake at the runtime's doors is not
built.

**Measured** with the same flood (26 December 2026, six runs with the brake and two without): at most 2,900 messages
wait instead of 26,900, the host finishes 262 to 309 runs a second while it refuses the rest (310 to 314 before), and the
quiet run's first request leaves after 5 to 6 seconds in the middle and at most 13, instead of 38 and at most 71. The
request is a background job that the run's first turn queues, so it waits behind the queue more than once; a quiet run
that is one start and nothing else finishes in 2 to 3 seconds in the middle and at most 7. A simple workflow on a host
that keeps up costs the same as before. On a host that just started (`server-tenant-start-load limited 30000`: 32 callers
in the host's own process offer 30,000 starts as fast as they can) the host takes 5,300 to 9,200 starts in nine runs and
refuses the rest, where it took 26,991 before, and the quiet tenant's slowest start takes 26 to 52 seconds instead of
157.

## Fair scheduling within a pass

**Worker scheduling (layer 2):**

1. **A turn budget per pass (K3, in-memory).** A pass runs at most `PassTurnBudget` turns, flushes, and returns `TimeSpan.Zero` while
   ready work remains. Layer 1 then runs its other scopes before this one again. The flush cap stays. A pass also runs
   no further turn once its turns have taken a quarter of the lease. The host renews the lease only while passes
   complete within it ([ownership and fencing](ownership-and-fencing.md), "Liveness follows the Worker's passes"), so
   a pass of many slow turns would otherwise lose its work with the lease and begin the same work again. A batch that
   the store refuses is committed one turn at a time to find the turn to park; the refused batch and those commits get a
   quarter of the lease together, and the turns that are left are offered again by the next passes.
2. **Deficit round robin by tenant (K3, in-memory).** The ready instances are grouped by the tenant on their row. Each round gives every
   tenant with ready instances a quantum of turns (its weight; equal by default). Within a tenant, instances rotate: a
   newly ready instance joins the back of its tenant's queue, in the order its oldest deliverable message was
   observed, and an instance that takes a turn and is still ready goes to the back. An instance therefore takes at
   most one turn before every instance ahead of it in its tenant's queue has taken one. A cursor carries the rounds
   from pass to pass; a reset drops it with the rest of memory. The ordinal order of today starves high ids once a
   budget exists, so it goes.
3. **An age hint for layer 1 (K3, in-memory).** `RunWithAgeAsync` returns the next delay and the age of the oldest
   deliverable message the current owner has observed, measured from its observation or due time, whichever is later.
   The built-in runtime works in rounds: every scope with ready work gets one budgeted pass per round, and within a round
   the scopes go in order of their oldest waiting work, scope order breaking ties. The age orders a round and never
   gives one scope a second pass before every other ready scope has had one. Layer 1 learns an age and nothing about
   tenants or messages. A node's shared Worker still coalesces its virtual scopes into one actual pass and reports
   a separate age for each scope. An unknown age sorts after known ages.

The per-target order rule is unchanged: a target's messages are handled in `seq` order, and one sender's messages to
one target arrive in the order sent. The selection only chooses which instance takes the next turn.

**Cost.** Keep the ready queues in memory. The K3 pass scans the ready actors and sorts newly ready actors by observation
order before they join the queues. The in-memory store supplies the tenant from the admitted exact creation. There is
no database call. K4 qualifies the tenant column and provider loads. The age hint scans locally ready messages after
the pass and needs no database call.

The in-memory `--pass-turn-budget-check` and `--tenant-pass-check` run the real Worker. They cover a perpetually
productive actor, equal and weighted rounds, a cold owner, and a weight spread across passes when the tenant has one
ready actor. The tests check per-actor order, the pass cap and the quiet tenant's first turn. The
`--scope-age-check` and runtime `scope-rounds` check cover future timers, a shared Worker and the built-in node's
oldest-first rounds.

**What it cannot do.** The poll stays first in, first out: one query, one index. A tenant's message beyond the poll
window is not in memory, so the in-pass selection cannot reach it. The ingress threshold limits how far outside starts
and commands can deepen that window, which is why the two come together; internal arrivals and the fan-out of outside
publishes can still deepen it. A poll per tenant needs a tenant column and index on `message` and one poll per active
tenant: a later option, if measurements show the need.

## Virtual partitions and the Cluster profile

- **Per virtual partition.** The owner's decisions of 16 November fix 1,024 virtual partitions with a fence row each
  ([PARTITIONS.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/PARTITIONS.md)). The bound, the estimate and the `backlog` field are per
  virtual partition, so the store-wide ingress threshold is 1,024 times the high-water mark. Internal arrivals can take
  the due rows above it.
- **Range ownership (built in K1).** A node's one worker owns a set of virtual partitions, possibly scattered, with
  one pass. The turn budget and the round robin span the set; the capped count runs per behind virtual partition of
  the set.
- **Embedded.** One node: admission is exact, and the pressure list is local memory.
- **Cluster.** Each host runs its own limiters, which its local owners share. The rate is not divided by the number of nodes,
  so a tenant can start more when a host is added. What protects the shared database is the backlog limit per partition,
  which all hosts see. The balancer counts nodes and does not see load; with a fence row per virtual
  partition, moving one hot virtual partition is one release and one take (PARTITIONS.md), so load-aware rebalancing is
  cheap to add later. Placing a tenant's unkeyed starts on a subset of virtual partitions (shuffle sharding) would
  limit a burst's reach. It conflicts with inline execution, which places a start in a partition the receiving node
  owns, so it stays a later option.

## The relation to ETL's credit protocol

A credit protocol is cooperative flow control between instances, in layer 3: a producer keeps at most C requests
outstanding and sends the next only when a completion returns a credit. The ETL spike does this for children
(`EtlState.Pending`, `RangeInput.Credit`). Measured: at 4,096 leaves, fanout 64 and credit 8, the observed maximum
outstanding per coordinator was 8 in both the tree and the direct run (rerun at `433c79341`, exit 0). The
`--mutate-credit` control, which admits one extra child, fails the credit check with 9 observed (exit 1). The spike
runs on the in-memory store, and its credit is local to each coordinator (ETL.md).

The engine's mechanisms are the safety net for models that do not cooperate, and credits keep a cooperating model away
from them:

- A consumer's inbox holds at most C messages from one producer. A credited pipeline stays under a virtual partition's
  high-water mark only if the outstanding credits of all producers that send into that virtual partition add up to
  less than the mark; each producer's C must then be well below it. Credits alone do not ensure that.
- Credits travel as ordinary messages and completions, so they need only the turn contract.
- Admission never touches them: they are messages between instances.
- Native's parallel ForEach with a degree of parallelism is the same pattern inside one instance.

The engine does not implement credits; ETL ships them as part of its model.

## Release 1: the basic form

The sketch's release 1 scope names "admission control with bounded inboxes". Proposed contents:

- `IAdmission` on every ingress path, with per-tenant token buckets and an in-flight limit per host.
- The tenant from the bound scope and a tenant column on every tenant-keyed record, as [tenancy](tenancy.md) defines;
  the instance row's column, which the sketch's data model already lists, is the one turn selection reads.
- Limits on the background jobs of a host and of a workflow, and a pause for workflows while the job queue is full. Built.
- The ingress threshold on due depth per virtual partition: the `backlog` field, the capped count with its index, and
  the pressure list, with 503 refusals and the exemptions for control commands and operator actions.
- The cap on sends per turn and the parallel ForEach cap.
- The turn budget per pass, deficit round robin by tenant, and the age hint.
- Metrics for due depth per virtual partition and refusals by reason and tenant, named by the observability page.

Defaults (rates, high and low water, budget, sample interval, send cap) are set by the release 1 cost runs. Proposed
starting points, all unmeasured: `PassTurnBudget` 500 (equal to `MaxBatch`), high water 10,000 and low water 8,000 due
rows per virtual partition, a 5 s sample interval, 10,000 sends per turn. The send cap applies to every turn
unchanged, model and actor-type turns alike; a cascade page is an engine commit of at most `P_cascade` = 1,000 entries
and one `engine.cascade` (proposed, fifth review R5-B2).

**Later:** hard running-instance quotas, a poll per tenant, a per-tenant share of a virtual partition's depth, charging
an outside publish for its matches, priorities, load-aware rebalancing and shuffle sharding.

**Verification for release 1:**

- Simulation invariants:
  - with deficit round robin and the rotation within a tenant, an instance at position k in its tenant's queue takes
    its turn within ⌈k / q⌉ rounds, where q is its tenant's quantum; a round is at most the sum of the quanta of the
    tenants with ready instances, in turns, spread over passes of at most the budget. Instances that become ready later
    join behind it and do not move it back. A reset drops the queues, and the bound starts again from the new owner's
    first pass;
  - a refusal writes no row;
  - an internal send is never refused.
- Mutations: ordinal selection under a budget (starvation), an unbounded pass, and a store-side refusal of a sent
  message (a rolled-back batch).
- A two-tenant stress test on PostgreSQL: one tenant bursts 100,000 starts and the other trickles. It records the
  quiet tenant's start-to-first-turn latency at the 99th percentile and its refusals, with admission on and off.

## Decisions (owner, 16–17 November 2026)

The owner took these on 17 November; the [decision register](decisions.md#the-seven-design-now-answers-1617-november) lists them with
the rest of the engine's. Rejected options are kept for the record.

1. **Running-instance quotas in release 1: none (a).** Rates and the ingress threshold only. Rejected: (b) soft quotas
   from a projected count per tenant; (c) hard quotas through a quota actor per tenant.
2. **The backlog estimate goes on the virtual partition's fence row (a).** Rejected: (b) the node heartbeat row.
3. **A turn above the send cap fails and the instance parks (a).** Rejected: (b) no engine cap.
4. **`InboxFull` exempts only the commands that shed load (a):** `Suspend`, `Terminate`, `Delete` and discard of parked
   work, under an operator rate; `Resume` and retry obey `InboxFull`. Rejected: (b) exempt every control command and
   operator action; (c) no exemption.

## Contract and evidence

The [design sketch](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md) states the question and the release 1
scope. The [storage model](storage-model.md) gives the poll and the inbox records, and [ownership and
fencing](ownership-and-fencing.md) the fence row this page extends. The prototype's
[DESIGN.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/DESIGN.md), [FINDINGS.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/FINDINGS.md) sections 9
and 19, [PARTITIONS.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/PARTITIONS.md) and
[ETL.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/models/Etl/ETL.md) hold the built and measured evidence cited here.
