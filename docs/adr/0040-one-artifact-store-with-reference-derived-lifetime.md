# One Artifact Store with Reference-Derived Lifetime

Status: accepted (2026-07-10; ratified in the same grilling session as ADR 0038)
Amended: 2026-07-13 by spec 092 to include retained workflow-execution roots and race-safe GC
Amended: 2026-07-16 by spec 097 to make retention transitive across immutable executable dependencies
and to fence closure-root creation against collection
Amended: 2026-12-08 by spec 1255, approved by the architect
([approval](https://github.com/elsa-workflows/elsa-foundation/pull/6637#issuecomment-7512343155)), to record workflow-dispatch records
as a third root set
Plan of record: `docs/plans/content-addressed-executables-and-inspector.md` and
`specs/220-domain-owned-apis/`

The transient test-run executable store is retired: all executables live in a single content-addressed
store, scope and expiry move to the Source Reference, and artifact lifetime is derived from reference
liveness plus retained workflow-execution roots.

## Context

The transient test-run executable store (`InMemoryTransientWorkflowExecutableStore`,
`WorkflowExecutableScope.TransientTestRun`) conflicts with content-addressed executables (ADR 0038): a
test run of a draft behaviorally identical to a published version would mint the same artifact id in a
second store ("one id, two objects"), and scope/expiry are per-publish facts living on the artifact —
exactly the category ADR 0038 moves to references.

The original reference-only rule is insufficient once a workflow execution has pinned an executable.
Publication or test-run references control whether new executions may start, but an existing execution
must continue to inspect and resume from its exact pinned artifact after those references are retired.
Deleting that artifact would leave otherwise valid continuation state permanently unresolvable.

Artifact creation and root creation are also separate durable writes in some providers. A collector that
checks for roots and then deletes without a grace period or final conditional recheck can race a publish,
test run, restore, or execution checkpoint and remove an artifact while it is becoming reachable.

## Decision

Unify on a single artifact store and move scope and expiry to the Source Reference. A Test Run creates
an expiring reference (source: the draft snapshot) instead of a transient artifact.

Artifact lifetime is derived from the transitive executable-dependency closure of the union of two
durable root sets:

1. artifact IDs named by live Source References; and
2. artifact IDs pinned by retained workflow-execution records.

> **Amendment (spec 1255, accepted 2026-12-08, approved by the architect: [approval](https://github.com/elsa-workflows/elsa-foundation/pull/6637#issuecomment-7512343155)).**
> A third root set:
>
> 3. artifact IDs named by workflow-dispatch records whose status is `Pending` or `Started`.
>
> Once the child execution exists, its own execution record is a root as well (set 2). A dispatch that reaches a
> terminal status, `DispatchFailed` included, releases this root. The distinct pinned-artifact query requirement
> below covers this set too. The runtime already applies this root; a `DispatchWorkflow` whose target is resolved
> when the step runs ([spec 1255](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1255-dispatch-computed-target/spec.md) FR-007) depends on it, because
> such a child is in no parent's dependency closure. Example: a step chooses `acme-handle-order` version 3 and
> commits; version 4 replaces it before the child starts; the dispatch record keeps version 3 until the child
> exists. Open point: the dispatch record is written by the parent's checkpoint, whose root-write leases cover the
> parent's closure only, so an executable chosen at run time is not fenced between the step's resolution and its
> commit. Collection in that window ends the dispatch as `DispatchFailed`.

The workflow-execution record itself is the retention root. Elsa does not create a duplicate execution
Source Reference. The root applies for every retained execution status, including pending, running,
suspended, completed, canceled, and faulted. Completion does not release the root; removal under the
workflow-execution retention policy does.

> **Status note (2026-09-16).** The workflow-execution retention policy this decision depends on has not been
> built. Nothing in Elsa deletes workflow executions today, so every execution remains a root and pinned artifacts
> are never reclaimed. The decision above is unchanged; the policy it assumes is planned in
> [#1770](https://github.com/elsa-workflows/elsa-foundation/issues/1770). A reachable parent artifact retains every exact child
artifact named by its immutable dependency edges, recursively. Shared and diamond-shaped dependencies
are retained once by full artifact ID/hash identity and remain protected while any root reaches them.

Runtime persistence must expose a provider-efficient distinct pinned-artifact query. Loading every full
workflow-execution record into application memory during each sweep is not an acceptable implementation
of that contract.

Deleting an executable through ordinary lifecycle operations means retiring its publication or test-run
references. Physical deletion follows only through GC after no live reference and no retained execution
points to the artifact.

GC must additionally protect artifacts inside a configurable creation/staging grace period and close the
check-then-delete race with a final conditional root check, provider transaction, or equivalent deletion
guard. A root created concurrently with a sweep must win over deletion. Before a publication or
execution establishes a durable root, it acquires root-write leases for the root's complete validated
dependency closure in deterministic artifact-ID order; partial acquisition releases already-acquired
leases. Collection repeats transitive reachability while holding each deletion guard before removing an
artifact. Expired or retired reference records may be pruned independently; trigger projections do not
count as artifact-retention roots.

Closure traversal validates every edge using the full child artifact ID/hash identity and fails closed
for missing artifacts, hash mismatches, conflicting identities, or exact-identity cycles. A traversal or
root-query failure retains artifacts for a later sweep rather than risking deletion of reachable code.

> **Status note (2026-12-25, #7306).** The cleanup is built. Every host runs it once an hour. It does not walk the
> closure: a table holds which executable runs which, a child is needed while any parent names it, and it goes in a pass
> after its parent. The grace period is five minutes after the last save and is not configurable. Besides published
> versions and runs, these keep their executable: an accepted trigger delivery, a failed one that an operator can still
> retry, a scheduled start, an event registration, and the last version unpublished from a slot, which Restore needs.
> The same pass deletes delivered trigger deliveries and event receipts a week after they were accepted, and failed
> deliveries after 30 days.

## Considered Options

- Keep two stores with segregated transient and durable artifacts. Rejected because the same artifact
  id could exist in both, undermining the content-addressed model, and scope would remain
  artifact-level state.
- One store with reference-carried scope/expiry and derived artifact lifetime. Accepted because it
  repeats the ADR 0038/0039 move — per-publish facts belong on the reference — and turns the transient
  store into a retention policy.
- Mirror every workflow execution as another Source Reference. Rejected because the retained execution
  record already pins the exact artifact and is the lifecycle authority; duplicating it creates a second
  record that can drift and confuses start authority with continuation retention.
- Keep reference-only GC and rely on executions to finish before references retire. Rejected because
  completed executions remain inspectable, suspended executions may resume later, retention duration is
  independent of publication duration, and failures or administrative unpublish can retire references at
  any time.

## Consequences

`WorkflowExecutableScope` leaves the artifact; dispatch and the test-run handler read scope/expiry
from the reference they dispatch through.

GC is no longer correctly described as a reference-only two-query sweep. It may still prune references
and artifacts in separate phases, but artifact eligibility is computed from live references, retained
execution pins, their transitive executable-dependency closures, and creation grace, followed by a
race-safe final closure check.

Root writers and durable persistence providers must support closure-wide lease fencing. The additive
root-identity lease operation preserves compatibility with older providers, while providers that persist
dependency-bearing artifacts must implement full-closure acquisition to provide the race guarantee.

`IWorkflowExecutionStateStore` (or a narrower Runtime-owned query seam) must support distinct retained
artifact IDs without materializing every execution. Persistence implementations must keep that query
consistent with saving and removing workflow-execution records.

Collectors must be conservative when a retention-root query or conditional deletion check fails: an
artifact remains stored and the sweep is retried. This can temporarily leak storage but cannot break a
retained execution.

Free equivalence signal: when a draft's test run resolves to the same artifact id as a published
version, Studio can report "this draft is behaviorally identical to published vN" without any diffing.
