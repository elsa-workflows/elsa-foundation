---
status: accepted
date: 2026-11-17
---

# Clean-slate execution kernel: actor runtime, durable actors, execution models

Curated Essentials and stock Workbench now use Actor Foundation for Native and Flowchart workflows
on SQLite and PostgreSQL. See the [implementation and release evidence](../architecture/README.md#implementation-and-evidence)
and the [owner's release scope](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7142657677)
for the decisions implemented in this release.

Status: accepted with conditions (18 November 2026); proposed on 17 November 2026. Program
[#4229](https://github.com/elsa-workflows/elsa-foundation/issues/4229), gate 2. Gate 2 granted design approval at the
reviewed revision `addffea7c850063d1ebe710b07866ff1640a93cb`, on the eighth independent architecture review's verdict,
APPROVE WITH CONDITIONS, with 0 Blockers, 0 Majors and 3 Minors
([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-6990560103)). The approval covers
the design. Implementation starts at K1, the prototype Worker refactor, before product wiring. Product slices follow from K2, behind a host switch, with the old core the default until gate 4. The work lands milestone by milestone under the
[program plan](../program-goals/clean-slate-kernel.md#milestones); the implementation evidence is owed at K1 to K12,
and the review's conditions stay open in the plan's [gate 2 conditions](../program-goals/clean-slate-kernel.md#gate-2-conditions)
until their evidence lands. The decisions below are the owner's, listed with dates and sources in the
[kernel decision register](../architecture/decisions.md). Detail lives in the [architecture references](../architecture/README.md)
and the [design sketch](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md); this record does not repeat it.

## Context

**Cost.** Elsa 4's runtime core pays many database calls per workflow. For the same reference workflows:

| Workflow | Elsa 3.10.1 default, SQLite commands | Elsa 4 Balanced (11 November), SQLite commands / PostgreSQL round trips | Kernel prototype Balanced, SQLite engine calls (commands) / PostgreSQL round trips, fence in the batch |
|---|---:|---:|---:|
| Ten WriteLines | 29 | 64 / 48 | 5 (3) / 2 |
| HTTP request with its response | 15 | 83 / 80 | 5 (3) / 2; 0 / 0 inline in Ephemeral |
| Fork, join, one resume | 25 | 131 / 142 | 26 (18) / 11 |

Sources: Elsa 3 measured 15 November ([receipt](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/evidence/elsa3-cost/RECEIPT.md), default
configuration, counted until the call returned; its "not apples to apples" section lists the differences in
guarantees). Elsa 4 and the kernel from [NATIVE.md section 5](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/NATIVE.md#5-what-it-costs)
and the [#2531 closeout](https://github.com/elsa-workflows/elsa-foundation/issues/2531), which gives 64 and 48 on main
at its close. Ten Durable WriteLines cost 230 PostgreSQL round trips on Elsa 4 and 22 on the prototype. The kernel
figures are prototype measurements; no kernel product exists.

**Why a new core.** Epic #2564 cut Elsa 4's calls slice by slice and was closed as superseded on 16 November. Four
design review rounds of a journal-first redesign (ADR 0098, open PR #4176) each found the fixes keeping the current
core's per-entity stores and handler reads. On 12 November the owner chose a clean slate: unreleased code, any API and
any ADR about the current architecture may change. His requirements: fast and well architected; Elsa native workflows
and other execution models (BPMN, ETL, agents, models not yet known); persistence as an abstraction with EF Core as one
provider and MongoDB possible; the actor model as its own replaceable layer; synchronous HTTP handled by a workflow.

**Evidence.** A standalone prototype (`prototypes/kernel-model/`, on main since #4250–#4260) carries the design:
deterministic simulation with mutation checks in CI, store conformance on PostgreSQL, SQL Server, SQLite, MySQL and
MongoDB, a runtime conformance suite (with an Orleans reference adapter until its retirement on 19 November), killed-connection stress, and native, Flowchart
(graph engine), StateMachine, BPMN, ETL, agent and values-by-reference spikes. Its [README](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/README.md),
[DESIGN.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/DESIGN.md) and [FINDINGS.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/FINDINGS.md) record
what is built, run and unverified. Prototype checks are design evidence; they qualify no product.

## Decision

### 1. Three layers

| Layer | Owns |
|---|---|
| 1. Actor runtime | Placement of ownership scopes on nodes, activation, one pass at a time per scope, wake-ups |
| 2. Durable actors | The durable inbox, the fenced atomic commit of a turn's state and sends, timers, background jobs, events, poison handling, the journal, over the persistence abstraction |
| 3. Actor types | What an actor does with its messages. A workflow instance is one actor type that runs an execution model; job and plan actors are others |

Runtimes host partitions only, and the built-in runtime ships ([sketch, three layers](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md#three-layers)).
Layers 1 and 2 together are the kernel's built-in **foundation**: an actor implementation on the database. Layer 3 is
where Elsa adds its own capabilities, behind a strong contract, and a whole foundation is what can be replaced there
(owner, 16 and 19 November; Non-goals). The Orleans reference adapter, which hosted each partition as a grain under
this foundation's layer 2, was retired on 19 November for that reason.

### 2. The turn contract

*Owner decision 1 of 19 November ([the foundation contract](../architecture/foundation-contract.md#owner-decisions-19-november)),
approved with conditions by the independent architecture review on 19 November at `2825b0ed1` ([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7010917998)):
the paragraph below is the earlier approved text of 18 November; under the approved contract `SendOptions.DueAt` becomes the `dueAt`
argument of `Send`, `JobSpec` is `(Key, Arguments)` with the effect key inside the arguments, `TurnAsync(ITurn)` and
`ExecuteJobAsync(IJob)` stay, and `RestoreWaits` returns `TimerSpec`, `JobSpec` and `SubscriptionSpec`.*

An execution model implements `TurnAsync(ITurn)` and `ExecuteJobAsync(IJob)` over opaque state. A turn reads its
inbox and state in memory and produces new state, sends, timers, subscriptions, jobs and journal entries; the kernel
commits them atomically at the turn's end and only there. Everything that crosses an instance boundary is a message; no
instance reads another's state. The inbox alone says what is owed
([sketch, the execution model contract](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md#the-execution-model-contract)).
A turn runs with its instance's tenant, which it reads as `ITurn.Instance.Tenant` and cannot change: `Send`, `Start`
and `Publish` take no tenant, and everything a turn produces carries the instance's tenant
([tenancy](../architecture/tenancy.md#where-the-tenant-comes-from)).
Recovery in place adds three proposed obligations to the contract, a coordinator design choice of the gate 2 fix
round, not an owner decision ([register](../architecture/decisions.md#the-gate-2-fix-round-17-november)): each model
implements `RestoreWaits`, which returns the waits its committed state holds, each timer as a `TimerSpec` (the id
`Send` returned, its kind, payload and absolute due), and arms a timer it may restore with `SendOptions.DueAt`, an
absolute time on `ITurn.Now`'s clock that the kernel writes unchanged; each job comes back as a `JobSpec` (job key,
arguments captured at arm, effect key) and each subscription counts toward the plan's bounds (fourth review, also a
coordinator design choice, [register](../architecture/decisions.md#the-gate-2-fourth-review-round-18-november))
([observability](../architecture/observability.md#recover)). Termination is bounded kernel work (fifth review, a coordinator design choice, [register](../architecture/decisions.md#the-gate-2-fifth-review-round-18-november)): a terminate's cascade is a durable obligation that layer 2 discharges in pages of at most `P_cascade` entries, with an idempotent job cancel, and every terminate of that cascade carries a kernel-only cascade origin mark that each recipient checks against its recorded parent in every state, while a model's own `kernel.terminate` keeps its existing authorization ([observability](../architecture/observability.md#every-park-operation-names-its-park)). Events reach waits without a clock: every publish, a turn's or an outside one, is a publish ticket whose match step reads the committed subscriptions, so a wait that did not ask for kept events receives every event accepted after it committed and an earlier one only while that step is outstanding, with no clock bound, and a wait that keeps events is entitled from max(its registration, the tenant's sweep horizon plus 1 ms) to every event whose window was open, which the sweep keeps while the wait's catch-up on that key is outstanding (fifth review, a coordinator design choice, [register](../architecture/decisions.md#the-gate-2-fifth-review-round-18-november); the non-keeping wait's window is an owner decision of 18 November, [register](../architecture/decisions.md#the-gate-2-sixth-review-round-18-november)). The sixth review's repairs are coordinator design choices too ([register](../architecture/decisions.md#the-gate-2-sixth-review-round-18-november)). A live row's envelope check reserves its model's terminal growth, reported by the layer 3 hook `TerminalGrowth(state)` (Native: 7 bytes per open invocation inbox and 23 per non-final receipt, measured; 0 for a model with no terminal growth), beside its registries at the marker's sizes, so a terminate's ending commit always fits; a terminate drain withholds physical job entry, and a model's own job cancel is the cascade's idempotent cancel. Event deliveries are bound to a publication: an event row's 16-byte `Incarnation`, a random value the kernel generates, enters the match digest, the delivery id and the outside publish ticket's id (version 2 of the canonical encoding), so a later publication of the same key and event id never collides with an earlier one's delivery or receipt. A keeping wait's catch-up is one chain with a stable `CatchUpId`, and its coverage is keyed by the subscription incarnation and that id. Match steps page subscriptions and meet steps page matches, each within a byte allowance. The seventh review's answers ([register](../architecture/decisions.md#the-gate-2-seventh-review-round-18-november)): a live row's envelope check counts the projected terminal row, so `CustomHandles` and every other variable-length field are counted at their encoded size beside the state, its terminal growth and the registries, and a fixed reserve covers only the bounded fields (a coordinator design choice); and a turn's event id carries the reserved first code unit `~`, while the outside publish refuses `InvalidEventId` any caller event id provider-equal to one starting with `~`, so workflow-issued and caller-issued event ids never share an event row (an owner decision of 18 November).

### 3. The foundation contract

*The owner's wording of 19 November (decision 1 of [the foundation contract](../architecture/foundation-contract.md#owner-decisions-19-november)),
approved with conditions by the independent architecture review on 19 November at `2825b0ed1`
([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7010917998); the review ran on Claude Fable at the owner's choice, with 0 Blockers, 0 Majors, 8 Minors and
4 Conditions, FC-C1 to FC-C4, in the plan's gate 2 conditions). The earlier approved wording of 18 November, at
`addffea7c`, is kept for comparison:*

> **Four logical seams.** Layer 2 offers four logical seams: **commit** (append a fenced batch), **ownership** (take,
> renew, lose authority), **delivery** (route a message identity, deduplicate, keep one sender's order) and **read
> models** (every non-owner query). A storage provider implements all four as one unit. A send is recorded atomically
> with its sender's state and may be delivered later. The prototype's `IKernelStore` and `IActorRuntime` still combine
> them; the split is part of the first product slice's design
> ([round 5 H paper](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/log-profile-contract-sketch.md)).

Layer 3 sees a foundation through one contract in plain domain words: the **actor turn** (what an actor type receives
and returns: its inbox, state, sends, timers, jobs, events, subscriptions, children, journal entries and live output,
all landing in one atomic outcome), **ingress** (an outside add, request, publish or start subscription under a bound
scope, addressed to a ref, a caller key, an event key, which makes it the outside publish, or a start spec) and **read models** (every non-owner query, with
opaque handles, selections and page tokens). A foundation implements all of it as one unit and supplies the guarantees
itself: serialized turns per actor within each owner, fenced commits across owners, the atomic outcome,
at-least-once delivery deduplicated per sender, target and id in one
sender's order, durable timers as messages, jobs that run at least once with a result applied once, events matched to
committed subscriptions, children with their notices and a terminate cascade, commands delivered alone, Park and
recovery from the actor type's restore plan, tenancy and exact refs (cases FC-1 to FC-18). A send is recorded
atomically with its sender's state and may be delivered later. Commit, ownership, fences, epochs, positions, leases,
node records and `IKernelStore` are the built-in foundation's own and never cross the contract; `IKernelStore` stays
its way to swap EF Core, MongoDB and in-memory storage. Every ingress takes the tenant only from a `BoundScope` (the
owner's tenancy decisions of 17 November, [tenancy](../architecture/tenancy.md)); how the built-in foundation keeps
tenants apart is stated under section 5.

### 4. Deployment profiles

Persistence mode, actor runtime and provider vary independently; a profile is a named preset. **Embedded** (built-in
runtime, one node) and **Cluster** (built-in runtime, partitions shared over nodes) ship in release 1. The Orleans
profile is withdrawn with the adapter (owner, 19 November): an Orleans or Proto.Actor deployment would come as a
foundation adapter behind layer 3's contract. **Log** (replicated-log groups) is planned and not designed. A workflow behaves the same under every
profile, and no capability flag makes it fail on one. Inline execution is chosen per workflow or route
([sketch, profiles](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md#deployment-profiles-not-runtimes)).

### 5. Virtual partitions and the fence

1,024 fixed virtual partitions, one fence row each: decided on 16 November and built by K1, the Worker refactor to
range ownership, accepted on main on 19 November at `0352a8cde`. A node's Worker owns a set of the 1,024, with a fence
row and a journal per virtual partition, and a commit over several of them fences each of their rows, locked in
ascending id. Rebalance moves the fewest partitions, so a node's partitions may be scattered (owner, 17 November:
PARTITIONS.md decisions 5 and 4). One owner node writes a partition; its commit lands only while the
row still has the owner's epoch and expected position, checked in the same transaction, so a stale owner never lands a
commit. A former owner's already-running code can overlap its successor's execution. Leases decide who should write.
The fence decides who can. A lease is held by the process, in one node record
its heartbeat renews, and covers every partition it owns; a partition row carries none (owner, 19 November; the
[node lease amendment](../architecture/decisions.md#the-node-lease-amendment-19-november), approved with conditions
by the independent review on 19 November ([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7006654424))). The kernel writes its own commit SQL on PostgreSQL,
SQL Server, SQLite and MySQL, with the fence in the batch; EF Core keeps the schema, migrations and cold paths
([ownership and fencing](../architecture/ownership-and-fencing.md),
[PARTITIONS.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/PARTITIONS.md), [COMMIT-SQL.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/COMMIT-SQL.md)).
*Amended 23 December 2026:* [ADR 0102](0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md) replaces the handwritten commit SQL
with a writer that builds its SQL from the EF model. The fence stays in the batch.

**Tenant identity in the built-in foundation** (the owner's tenancy decisions of 17 November, moved here from section 3 on 19 November with the foundation contract, which the independent review approved with conditions the same day, wording unchanged; [tenancy](../architecture/tenancy.md)). Every ingress takes the tenant only
from a `BoundScope`, the bound persistence scope of ADR 0097's binder, and refuses a request without one. Every name a
caller chooses is stored tenant-qualified, `Q(t, n)`, under a canonical tenant-id grammar, so store-wide deduplication,
event matching and the effect key never cross tenants; every tenant-keyed record also carries a `tenant` column that
the owner checks on load and consumption. Release 1 runs only the shared store: tenants share one database and its
1,024 virtual partitions. On SQL Server and MySQL every column holding a tenant id, an actor id or a tenant-qualified
name has one pinned, non-locale collation, used in every expression over it, so `Q` stays injective whatever the
database's default collation is. A caller key resolves its actor id through a binding row unique under that collation, written by
insert-or-read before routing, so equivalent spellings reach one actor; a keyed request's operation id is compared exactly and
stored as a digest, while an operator command's operation id stays its outside id `Q(t, operation)` (fourth review R4-M6, a coordinator design choice).

### 6. Persistence modes

The author chooses per workflow. **Ephemeral:** an instance that ends in its first turn without sending writes nothing,
and its short waits stay in memory. One that ends Faulted is always saved, so that it can be looked up: which steps ran,
and why it faulted. An author may choose the mode to keep data out of the database, so that record holds none of the
run's variables, inputs or outputs, and in a workflow that uses a sensitive value it leaves out every message and outcome
name. When a run has nothing else to commit and that save fails, the caller still gets the original fault. A Park is not a
fault of the workflow: when the engine itself fails in a turn, it keeps the start's exact input for a recovery, in this mode
too. A start that is handed over in the database needs a stored run, so an Ephemeral workflow that starts on a schedule or an
event is refused at publish, a standalone trigger does not accept it as a target, and starting it as a child faults the
parent's step. **Balanced** (default): one commit per wait; activities since the last commit may run again after a crash.
**Durable:** a commit after every activity. History is Full by default, with State and Minimal per
workflow, and viewer rows are projected from the journal after the commit
([NATIVE.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/NATIVE.md), [storage model](../architecture/storage-model.md)).

### 7. The effect key

Every activity attempt carries `{instance origin}/{node}/{iteration path}/{attempt}`, stable across replay and
takeover. In release 1 the built-in HTTP and email activities pass it as `Idempotency-Key` and `Message-ID`, as the
prototype's do. Side effects stay at least
once; deduplication is the receiver's
([ownership and fencing, side effects](../architecture/ownership-and-fencing.md#side-effects)).

### 8. Layer 3 is host-neutral

*The owner's wording of 19 November (decision 1 of the contract page), approved with conditions by the
independent architecture review on 19 November at `2825b0ed1` ([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7010917998)). The earlier approved wording of
18 November is kept for comparison:*

> Execution models, activities, Studio and the operator APIs depend only on the turn contract, the four seams and read
> models. They never see partitions, positions, epochs or SQL. Release 1 ships a contracts package that layer 3 builds
> against, and layers 1 and 2 as their own packages behind it.

Actor types, execution models, activities, Studio and the operator APIs depend only on the foundation contract of
section 3 and on the model contract layer 3 builds on its actor turn. They never see partitions, positions, epochs,
fences, leases, node records or SQL, and they store refs, handles, selections and page tokens as opaque strings.
Release 1 ships two contracts packages (owner, 19 November; names provisional): the foundation contract, which a
foundation adapter builds against, and the model contract, which an execution model builds against, with an
architecture guard, and layers 1 and 2 as the built-in foundation's own packages behind them; a future foundation
adapter supplies the same contract and passes the same conformance cases plus a contract-level run of the
simulation's workloads.

### 9. Replace whole layers and edges, never pieces of the commit

Timers, messages, events and subscriptions stay inside the fenced commit. Replaceable: storage as a whole unit, the
actor runtime, execution models and actor types, ingress adapters (brokers, webhooks, schedulers as idempotent message
inserts), egress through jobs or an outbox with the effect key, the wake notifier and a test clock. No external broker
is the inbox and no scheduler library is the timer engine
([sketch, extensibility boundary](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md#extensibility-boundary-owner-principle-15-november)).

*The owner's reading of 19 November (decision 1 of the contract page), approved with conditions by the
independent architecture review on 19 November at `2825b0ed1` ([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7010917998)); the paragraph above is the earlier
approved text.* Timers, messages, events and subscriptions stay inside the
foundation's atomic commit, which in the built-in foundation is the fenced commit. Replaceable behind the contract: a
foundation as a whole, execution models and actor types, ingress adapters on the contract's ingress, and egress
through jobs or an outbox with the effect key. Storage as a whole unit, the actor runtime, the wake notifier and a test
clock stay the built-in foundation's own swap points and are never offered through the contract. No external broker is
the inbox and no scheduler library is the timer engine.

### 10. Release 1 scope

Release 1 is 4.0 GA. The owner trimmed the scope on 24 November 2026
([decision](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7142657677)) and has amended it
since; this section states the current result.

**In:** the kernel with the built-in runtime, Embedded and Cluster; the native model with structured containers and
Flowchart on the extracted graph engine; synchronous HTTP; PostgreSQL tuned and SQLite for local development, with SQL
Server and MySQL engine support required for GA (24 December,
[#7095](https://github.com/elsa-workflows/elsa-foundation/issues/7095)); Studio on the new core with run views on the
projections; admission control, retention and delete, basic trace context and metrics, one-page recover of parked work;
complete value capture behind a host setting ([#5647](https://github.com/elsa-workflows/elsa-foundation/issues/5647));
Elsa 3 conversion in full ([#3052](https://github.com/elsa-workflows/elsa-foundation/issues/3052)); memory-only variable
storage and host-registered storage drivers (22 December,
[decision](https://github.com/elsa-workflows/elsa-foundation/issues/3052#issuecomment-7946106641)).

**Out:** native agents (24 December), compensation
([#6855](https://github.com/elsa-workflows/elsa-foundation/issues/6855)), StateMachine, parked-work discard, retry
selection and multi-page drain, the migration plan runner and simple instance migration, values by reference, and traces
and metrics beyond the basics.

**Toolbox (24 November):** core activities run, Timer and Cron included, except Compensation Scope, Compensate, Confirm,
the three BPMN activities, Create User Task and Read Line, which were to be hidden. Create User Task has since been built on the
kernel.

MongoDB remains a prototype. Its qualification and production support are [on hold](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7108927599). The storage contract remains provider-neutral.

#### Workflow background jobs for 4.0 GA

On 20 December 2026 the owner amended the release scope for background jobs within workflows. The following are
requirements for GA. [What is built](../architecture/job-workers.md#what-is-built) describes the current state.

1. Independent activities already eligible for background execution can overlap by default within a bound. Existing
   placement and dependency rules apply. Sequence stays ordered and workflow state writes stay serialized.
2. Extend the existing kernel job protocol to track multiple outstanding jobs on the same workflow root. Each job has
   its own identity, deadline, cancellation, recovery and result. Keep the protocol provider-neutral and the workflow
   owner its sole writer. When one job settles first, recovery must still find and continue the older outstanding job.
3. The host sets the per-workflow execution limit without a second author opt-in. The limit governs new worker
   grants. Lowering it defers new grants until capacity returns and leaves valid assignments intact through
   recovery. Queue admission and worker capacity remain separate from this execution limit.
4. Provide a public, replaceable worker abstraction and built-in local and remote execution. A remote attempt becomes
   eligible only after its job is durably admitted. The workflow owner accepts the result through its fenced commit.
   Repeated attempts can yield only one accepted result for the job.
5. Ownership of a job attempt is independent of ownership of the workflow partition. A valid assignment, attempt
   identity and deadline survive workflow owner changes. Rebalancing or failover alone must not restart healthy
   work. Only the current workflow owner can commit the job's result, once. Reject expired, revoked or superseded
   attempts. A repeat submission after a lost acknowledgement must not apply the accepted result again.
6. Pool selection is host policy. Eligible workers join the default pool automatically when no pool is configured,
   and untargeted work resolves to that pool. A worker assigned only to a named pool cannot pick up default work.
   Work targeting a named pool can run only in that pool, including for local execution and recovery. Membership
   alone grants no permission. Preserve worker authorization, tenant scope, compatible handlers and versions,
   capability checks, durable admission before remote pickup, and valid assignments through owner changes.
7. Detached `Effect.StartJob` queues durably without a default queue expiration. The originating workflow may continue
   as soon as the enqueue commits. It needs no worker acknowledgement. Enqueue, acquisition and execution start are
   distinct. The execution timeout starts when the worker begins the operation. Preserve durable ownership through
   settlement, even after the originating workflow ends, and retain the original idempotency key across recovery and
   retry. [`Wait.ForJob`](0101-unobtrusive-activities-on-the-kernel.md#3-a-generic-wait-and-trigger-contract)
   retains its schedule-to-result deadline, including queue time and downtime.
8. Count active worker assignments against the originating workflow instance across all pools and nodes, including
   detached work after the parent finishes. An unassigned job consumes no execution slot. Reserve a slot atomically
   when a grant becomes valid, and release it exactly once on settlement or invalidation. An assignment that
   survives owner transfer keeps its reservation and counts once. The reservation does not start detached work's
   execution timeout and does not keep its parent open.
9. The host-configurable starting default is two active worker assignments per originating workflow instance.
   This includes detached work across pools and nodes. Queue capacity and each worker's own capacity remain
   separate from this per-instance limit. Before GA, measure representative throughput, queue delay, completion latency and resource use at
   the default and with host overrides. Reassess the default using those results.
10. Automatic producer backpressure is the default for sustained overload. Slow the affected producer at a safe
    durable boundary before it creates additional work. A detached enqueue that commits still lets its workflow
    continue without worker acknowledgement. Hosts expose queue health and retain existing ingress and storage
    safeguards. No mode only reports pressure: a high limit of jobs per host has the same effect. Deferred choices
    include hard rejection of internally generated work and custom backlog policies.
11. Keep the existing pre-GA upgrade policy and schema review. Qualify changes on fresh disposable stores.
    Incompatible readers and writers must refuse before processing, including after a restart. The
    [RC migration freeze](https://github.com/elsa-workflows/elsa-foundation/issues/2580) and
    [schema review](https://github.com/elsa-workflows/elsa-foundation/issues/6906) retain their gates.
12. Modules register typed jobs, a contract and a handler, without depending on a scheduler. A replaceable worker keeps
    the identity of each job type. Elsa keeps the authority over assignment, deadline, cancellation, concurrency and
    result acceptance.
13. Elsa owns execution retries. A worker provider owns delivery, and a repeated delivery never starts another execution.
    A lost acknowledgement resubmits the result without running the handler again. A lost worker is recovered apart
    from a failure that the handler reports. A retry keeps the idempotency key and the original deadline, and stops
    when the workflow is cancelled.
14. A module declares which failures are safe to retry, with default settings. Without that declaration a failed job is
    not run again. A host can tune, limit or turn off retries, but cannot make another failure retryable. Workflow
    authors get no retry settings for single workflows or activities in 4.0.

The GA evidence must include a third-party runner using the public boundary, actual remote pickup while the workflow
partition owner stays fixed, and continuation of the same healthy remote attempt through a real owner transfer.
Verify lost-acknowledgement handling and stale-result refusal. Prove worker loss and redelivery separately, and
retain PostgreSQL owner-loss recovery with one job settled and an older one outstanding. Verify default execution
across eligible nodes with no pool configuration, isolation in both directions despite spare capacity elsewhere,
and recovery when the selected pool is unavailable. Verify that detached work queued beyond the former five-minute
budget survives restart, starts in its selected pool with the full execution budget and retains its effect identity.
A waiting activity under the same conditions keeps its original deadline. Verify competing grants for the last
execution slot and continued progress in an eligible pool while another is offline. Verify that a valid grant
keeps its slot across owner transfer and that worker loss or settlement releases it once, including on settlement
replay. Verify the default, an explicit limit of one, and a higher override across local and remote assignments.
Verify the automatic pause survives restart and production resumes as capacity returns. Preserve accepted work,
original deadlines, independent branches, eligible pools, draining, result delivery and recovery, with no
lost or duplicate jobs.
Pressure thresholds, worker capacity, the public API shape, transport and topology, unavailable-capacity policy,
protocol and storage representation, and migration remain open.
[Decisions 1–3](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7886915538),
[decision 4](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887197035),
[decision 5](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887326089),
[decision 6](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887486488),
[decision 7](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887823787),
[decision 8](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887865596),
[decision 9](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887988710),
[decision 10](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7888239770),
[decision 11](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7888314058),
[decision 12](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7968293292),
[decisions 13 and 14](https://github.com/elsa-workflows/elsa-foundation/issues/7295) and
[worker acceptance checks](../architecture/job-workers.md#acceptance-for-40-ga).

### 11. The seven design-now answers

The approved design pages record the 17 November decisions and any subsequent amendments, including the GA
workflow worker requirements above.

| Question | Page | Decisions in short |
|---|---|---|
| 1. Migrating running instances | [migrating-running-instances](../architecture/migrating-running-instances.md) | State versions per model and activity; release 1 migrates running and suspended instances at a turn boundary for the simple cases; a refused instance stays running |
| 2. Data lifecycle | [data-lifecycle](../architecture/data-lifecycle.md) | Retention worker over the instance-list read model; guarded shortened policy; delete plus values by reference now, per-instance keys in 1.x; clear journal envelope; every delete names tenant, instance, creation and terminal mark and is checked at the owner, with no force path; a deleted child's retirement marker keeps a bounded cancellation obligation, so its parent's later terminate still reaches its descendants (coordinator design choices of the fourth review round) |
| 3. Fairness and backpressure | [fairness-and-backpressure](../architecture/fairness-and-backpressure.md) | Admission at the edge; no running-instance quotas; backlog on the fence row; only load-shedding commands bypass `InboxFull` |
| 4. Large fan-out | [large-fan-out](../architecture/large-fan-out.md) | Release 1 caps a parallel ForEach at 1,000 items, degree 16 by default and 64 at most; a combiner tree after release 1; a parked child keeps its parent waiting |
| 5. Job workers | [job-workers](../architecture/job-workers.md) | Bounded same-root job concurrency, public worker replacement, and built-in local and remote workflow execution for 4.0 GA. Standalone jobs remain deferred. |
| 6. Observability | [observability](../architecture/observability.md) | W3C trace context on every message; stable metric names; recovery in place plus intervention; Park keeps each row by kept reason and full delivery handle; every resolution (recover, discard, terminate, delete, and a finite `Parked` window's expiry as an automatic discard, a coordinator design choice of the gate 2 fix round) is a bounded drain; every resolution except recover sends a waiting parent the one final notice its drain owed, and a recover sends none, so the child's later end sends the ordinary notice; the rows a recover released keep delivery precedence until consumed, and every Park selection names its instance (coordinator design choices of the fourth review round) |
| 7. Write volume | [write-volume](../architecture/write-volume.md) | Snapshot plus journal stays; values by reference in the same database, accepted by a PostgreSQL run |

The gate 2 review added an eighth page, [tenancy](../architecture/tenancy.md), with the owner's six decisions of
17 November (section 3).

## Non-goals for release 1

- **Alternative foundations.** Layer 3 is where Elsa adds its capabilities, behind a strong contract; a foundation
  provides what layers 1 and 2 provide today, and the built-in foundation is the kernel's database-backed actor
  implementation. After release 1, other foundations (Orleans, Proto.Actor, Dapr actors, Akka.NET) can plug in through
  foundation adapters. Each would need activation with single-writer turns, an atomic per-actor outcome write, durable
  timers delivered as messages, and at-least-once delivery deduplicated by id, with an actor outbox for per-actor
  guarantees. That is a research priority after release 1; release 1 protects the boundary with the contracts package
  (section 8) (owner, 16 and 19 November).
- The Log profile.
- BPMN (its prototype stream is parked until after release 1), ETL and its combiner tree, native agents and a dedicated agent
  model.
- MongoDB production support, on hold.
- Standalone Elsa.Jobs, named Hangfire and Wolverine adapters, a general queue product, and a language-independent worker SDK.

## Consequences

- **Clean break.** The old core is unreleased and holds no user data; its databases are local ones on developers'
  machines, deleted and regenerated at the switch (owner, 17 November). The activity library and definitions carry
  over with an adapted activity context; the runtime API and Studio's run views are re-pointed
  ([program plan](../program-goals/clean-slate-kernel.md)).
- **Costs accepted.** Failover takes about one lease (10 s) after a process dies; a process whose Worker is wedged on a
  hung store call is taken over within about three and a third leases plus a balancing round (the node lease
  amendment). Activity code runs at least once in Balanced. No instance
  reads another's state; lists and counts lag the projector. The whole state is rewritten at each commit, which values
  by reference bound. One shared database is the cluster's write ceiling. The sketch's
  [trade-offs](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md#trade-offs) list the rest.
- **Product work** comes in small PRs behind a host switch, with the old core the default until the switch. Changes to
  kernel behaviour need two independent reviews.
- **Budgets.** Ten WriteLines under Balanced: 32 SQLite commands or fewer and 16 PostgreSQL round trips or fewer, as
  deterministic product budgets (carried over from #2564 to gate 3).

## Alternatives considered

- **The current core with fixes (#2564).** Its delivered slices (#4089, #4166) left ten Balanced WriteLines at 64
  SQLite commands and 48 PostgreSQL round trips, against targets of 32 and 16; most of the rest was fixed per-run
  overhead around each drain. Closed as superseded on 16 November.
- **Journal-first core (ADR 0098, PR #4176).** A journal per run with a head row as fence, behind the existing ports.
  Four review rounds found blockers that came from keeping the old handlers' reads and writes. Superseded on
  12 November; the PR stays open until the owner sees its closure.
- **An actor framework as the built-in foundation's durable layer** (Orleans, Proto.Actor). Rejected for layer 2:
  Orleans calls are at most once and state and sends are never one atomic act; Proto.Actor persists by event sourcing
  per actor. A foundation adapter built on one of them must supply those guarantees itself (Non-goals).
- **Append-only storage, event sourcing or a log-only store as the default.** Measured write volume does not ask for it
  ([write volume](../architecture/write-volume.md)); a lazy snapshot stays the fallback spike and Log a later profile.

## ADRs this supersedes, amends or keeps

The superseded records took effect with the removal of the old core and are deleted; their links point at the last commit
that had them.

| ADR | Disposition | Why |
|---|---|---|
| [0001](https://github.com/elsa-workflows/elsa-foundation/blob/1daa9ec49d57237090aa2db76a5e9ced57d1d41f/docs/adr/0001-checkpoint-gated-activity-execution-inspection.md) checkpoint-gated inspection | Supersede | Viewer rows are projected from the journal after the commit |
| [0020](https://github.com/elsa-workflows/elsa-foundation/blob/1daa9ec49d57237090aa2db76a5e9ced57d1d41f/docs/adr/0020-runtime-checkpoint-commit-post-commit-work.md) checkpoint commit and post-commit work | Supersede | Its checkpoint-commit port and post-commit dispatcher go. The kernel records its durable obligations (sends, job tickets, publish tickets) in the fenced commit and acts on them afterwards from those rows: the recorded send of section 3, jobs and the projector. An HTTP response is live output, held in memory until its turn's commit lands and then released; it is never recorded, so a process lost between the commit and the release leaves the caller to the HTTP error and timeout contract of the plan's K8 |
| [0029](https://github.com/elsa-workflows/elsa-foundation/blob/1daa9ec49d57237090aa2db76a5e9ced57d1d41f/docs/adr/0029-runtime-execution-flows-through-the-pipelines.md) execution pipelines | Supersede | The drain dispatch point it wraps goes; any activity pipeline is a native-model question |
| [0031](https://github.com/elsa-workflows/elsa-foundation/blob/1daa9ec49d57237090aa2db76a5e9ced57d1d41f/docs/adr/0031-runtime-burst-execution-sticky-single-writer-drain-with-in-process-fast-path.md) sticky single-writer burst | Supersede | One owner per partition runs turns in memory; work items and the drainer go |
| [0032](https://github.com/elsa-workflows/elsa-foundation/blob/1daa9ec49d57237090aa2db76a5e9ced57d1d41f/docs/adr/0032-runtime-checkpoint-cadence-is-policy-driven-per-workflow.md) checkpoint cadence | Supersede | Persistence modes are turn boundaries (section 6) |
| [0033](https://github.com/elsa-workflows/elsa-foundation/blob/1daa9ec49d57237090aa2db76a5e9ced57d1d41f/docs/adr/0033-runtime-core-splits-contracts-from-engine.md) Runtime.Core split | Supersede | Release 1's package layout replaces those packages (section 8) |
| [0047](https://github.com/elsa-workflows/elsa-foundation/blob/1daa9ec49d57237090aa2db76a5e9ced57d1d41f/docs/adr/0047-replaysafe-activities-execute-as-fused-hops-with-precomputed-routing.md) ReplaySafe fused hops | Supersede | A turn runs many activities in memory; there are no hops to fuse |
| [0049](https://github.com/elsa-workflows/elsa-foundation/blob/1daa9ec49d57237090aa2db76a5e9ced57d1d41f/docs/adr/0049-runtime-alterations-use-snapshotted-atomic-jobs.md) alterations as snapshotted atomic jobs | Supersede | Owner, 17 November: migration widens to running instances at a turn boundary, through a plan actor. 0049 governs every runtime alteration; its parts and what replaces each are listed below |
| [0084](https://github.com/elsa-workflows/elsa-foundation/blob/1daa9ec49d57237090aa2db76a5e9ced57d1d41f/docs/adr/0084-runtime-commit-journal.md) commit journal | Supersede | The kernel's per-partition journal is the commit journal it proposed |
| 0098 journal-first core (PR #4176, not on main) | Supersede | Superseded by the clean-slate decision of 12 November |
| 0096 Elsa.Jobs (Codex branch, not on main) | Supersede | Standalone Jobs are rebuilt as a job actor type in 1.x |
| [0073](0073-ef-core-is-the-only-first-party-persistence-family.md) EF Core only | Amend | The kernel's commit SQL is hand-written per engine until [ADR 0102](0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md) replaces it with SQL built from the EF model. A future first-party MongoDB provider stays behind the storage contract and requires separate qualification. |
| [0074](0074-first-party-ef-stores-retry-in-bounded-application-loops.md) bounded EF retry | Amend | The kernel's commit classifies failures itself (reset, retry as is, park); 0074 keeps governing other stores |
| [0078](0078-workflow-executions-are-virtual-actors-and-cluster-membership-is-a-foundation-contract.md) virtual actors, membership | Amend | Virtual actors stay; ownership is per partition under a fence. How the membership contract maps to the built-in runtime's node rows is settled in the runtime slice |
| [0080](0080-elsa-4-simplification-decisions.md) simplification | Amend | D2's modes keep their names on turn boundaries; D0 gains the kernel program (owner, 17 November: now, with the proposal; the amendment and registry row are in the program plan's PR) |
| [0094](0094-agent-definitions-own-authored-content-and-providers-publish-activities.md) agent content | Amend, terminology | "Agent turn" becomes "agent request" when agents run on the kernel, since a turn is the kernel's term |
| 0052–0062 execution evidence | Removed | Never accepted; the program was closed as not planned |
| [0087](https://github.com/elsa-workflows/elsa-foundation/blob/917765bddd0a091f983d150f1533db7515b68f40/docs/adr/0087-etl-owns-its-execution-domain.md) ETL, [0088](https://github.com/elsa-workflows/elsa-foundation/blob/917765bddd0a091f983d150f1533db7515b68f40/docs/adr/0088-rules-owns-its-execution-domain.md) Rules | Removed | Built for the old core. The owner took both modules out of 4.0 on 25 December 2026; they come back as an execution model or job on the kernel, under the reserved domain names `Elsa.Etl` and `Elsa.Rules` |
| 0095 Decisions | Keep, revisit | Domain ownership holds; it runs as an execution model or job on the kernel when built |
| 0063 BPMN library, 0064 Flowchart dead paths, 0086 compensation | Keep | The kernel hosts Bpmn.Semantics; the graph engine keeps dead-path joins; compensation semantics are the models' |
| 0027, 0028, 0045, 0046, 0048, 0089, 0090 variables and value flow | Keep | Layer 3 native-model semantics; a step's unit of work commits with its turn |
| 0043 publication slots, 0038–0040 artifacts, 0079 host package sets | Keep | Definition, artifact and hosting rules; the route table is built from publications |
| [0077](0077-a-module-upgrades-in-place-only-when-its-persisted-schema-is-unchanged.md) schema upgrade | Keep, applied to the kernel | F14 withholding covers model state versions only. The kernel's own schema and protocol families, with every reader and writer (owned SQL, take and heartbeat, poll, sweeper, projector, viewer), follow 0077's coordination rule: a process refuses before it processes a family version it cannot read. The plan names the families, adds the refusal checks at K4 and a mixed-version rehearsal at K12, and documents the rollback floor ([plan](../program-goals/clean-slate-kernel.md#kernel-schema-and-protocol-compatibility-proposed)) |
| [0075](0075-oracle-is-not-a-supported-ef-core-engine.md) Oracle not supported | Keep | It fixes the four relational engines the owned commit SQL covers |
| [0076](0076-persistence-tooling-runs-inside-the-host-closure.md) persistence tooling in the host closure | Keep | The kernel's EF schema and migrations use the same tooling; the owned commit SQL needs no tooling of its own. [ADR 0102](0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md) carries this out |
| [0035](0035-serialization-unifies-on-the-alias-registry-and-retires-open-object-polymorphism.md) serialization alias registry | Keep | The kernel treats state and payloads as opaque; the native model serializes its state, messages and job arguments under 0035, with state versions added on top |
| 0097 multi-tenancy (PR #4156, open) | Amend, for kernel-generated keys | Owner, 17 November ([tenancy](../architecture/tenancy.md#decisions-owner-17-november-2026-by-card) decision 4): caller-chosen names are tenant-qualified as 0097 (a) requires, while generated ids, journal positions and value rows stay unique store-wide with a checked tenant column. Release 1 uses 0097's shared-store v1 baseline only. The tenant-id grammar (decision 5) constrains 0097's tenant catalog. 0097's author carries both into it; its own open questions stay with it |
| 0091 JSON data integrity (PR #3408), 0092 variable lifecycle (PR #4316), both open | Check when they land | Layer 3 value semantics; each must commit with the turn and keep to opaque state |

The remaining ADRs on main (0002, 0003, 0021–0026, 0034, 0036, 0037, 0044, 0050, 0051, 0066–0068, 0070, 0071, 0081–0083,
0085 and the EB series) concern authoring, expressions, Studio, APIs, identity, packaging, the agent harness or the
Extension Builder; none describes the runtime core or its persistence. ADRs 0030, 0041, 0042, 0065, 0069 and 0072 are
already superseded.

**ADR 0049's parts.** Release 1's only alteration is migration; the rest of 0049's alterations wait for their own design.

| Part of 0049 | On the kernel |
|---|---|
| A sealed snapshot of the target cohort before dispatch | Replaced: a plan actor selects from the instance-list read model with a cursor and records each batch in its state; the plan runner, a layer 3 operator service, sends one `Migrate` per instance with `SendAsync(scope, Ref(ref), id, Kinds.Migrate, payload)` under the operator's bound scope, with a deterministic id (a coordinator design choice under FC-C3) ([migration](../architecture/migrating-running-instances.md#plans-and-bulk-migration)) |
| One atomic job per target through the single-writer boundary | Replaced: the `Migrate` command runs alone in the instance's turn and lands in one fenced commit |
| Wire envelopes (kind, schema version, payload) with registered handlers | Replaced for migration by `Migrate`, one of the foundation contract's closed `Kinds` commands; open for other alteration kinds |
| Tenant-scoped idempotent submission | Replaced: operator messages are outside adds in the operator's bound scope, keyed by the tenant-qualified operation id `Q(t, operation)` with a `keep_until` ([observability](../architecture/observability.md#recover)) |
| Permission and execution-authority scope, provenance | Replaced: separate operator permissions per tenant, audited with principal, reason and outcome; the owner's tenant check on load and consumption, so another tenant's instance answers not found ([tenancy](../architecture/tenancy.md#every-operation)) |
| Durable per-target results | Replaced: outcome messages feed the plan-outcomes read model |
| Cooperative cancellation | Partly: "close plan" ends a plan with pending instances; cancelling work in flight is open |
| Redaction of deferred payloads from reads | Open |

## References

- [Kernel decision register](../architecture/decisions.md) and [architecture references](../architecture/README.md).
- [Design sketch, draft 5](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md) and the
  [walkthrough](https://vowful-mustard-pd8t.here.now/).
- [Program plan, coexistence, retirement and rollback](../program-goals/clean-slate-kernel.md).
- Prototype: [README](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/README.md), [DESIGN](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/DESIGN.md),
  [FINDINGS](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/FINDINGS.md), [NATIVE](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/NATIVE.md),
  [ENGINES](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/ENGINES.md), [MONGO](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/MONGO.md),
  [WRITES](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/WRITES.md), [COMMIT-SQL](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/COMMIT-SQL.md),
  [PARTITIONS](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/PARTITIONS.md).
