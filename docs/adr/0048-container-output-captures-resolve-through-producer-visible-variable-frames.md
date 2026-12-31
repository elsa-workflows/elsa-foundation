# Container Output Captures Resolve Through Producer-Visible Variable Frames

Status: accepted (2026-07-23; approved for [issue #1004](https://github.com/elsa-workflows/elsa-foundation/issues/1004); §4, §5 and §6 amended 2026-10-23, see [Unordered-capture amendment](#unordered-capture-amendment-2026-10-23))

This decision refines the accepted output-capture slice of
[ADR 0046](0046-output-binding-coercion-uses-pinned-value-representations.md), operationalizes the
container-frame identity described by [ADR 0027](0027-scoped-variable-references-include-declaring-scope.md),
and remains constrained by the atomic-result and causal-value-flow rules in
[ADR 0045](0045-workflow-value-flow-uses-role-owned-bindings-and-immutable-invocation-records.md).
It records an accepted architecture decision within the draft constitution's provisional gates; it
does not ratify or amend the constitution. ADR 0027 remains proposed; this decision accepts only the
stable declaration address, per-activation frame identity, and ancestor-visibility rules needed for
output-capture targets rather than ratifying ADR 0027 wholesale.

## Context

The first activity output-capture authoring slice lets an author bind a named activity-result
projection to a workflow-scope variable. Publication compiles that edge into a
`RuntimeOutputCapture` whose `ValueId` names the workflow variable, and runtime applies the encoded
value to the workflow execution's canonical root variable frame in the same checkpoint as the
activity completion. That target is unambiguous because one workflow execution owns one root frame.

A container-scoped variable has two different identities:

- the authored declaration address: declaring scope node identity plus stable variable reference key;
- the runtime storage owner: one concrete activation's variable frame.

One authored container can activate repeatedly, recursively, or concurrently. A loop body can
activate once per iteration, and parallel branches can either own distinct frames or share a visible
ancestor frame. Publication therefore cannot replace a container declaration address with one
concrete frame identity: those frames do not exist until runtime. Reusing a root-style `ValueId`
would also collapse shadowed declarations and repeated activations onto one apparent destination.

The runtime must resolve a capture relative to the activity invocation that produced the result. A
global search for the latest matching container execution would violate ADR 0045's causal-lineage
rule and would become nondeterministic under loops, retries, and parallel completion.

The earlier [spec 060](https://github.com/elsa-workflows/elsa-foundation/blob/e9dc08bb677e5f2712e0d9cc97eef0f23f20eb37/specs/060-runtime-activity-output-capture/spec.md) and
[spec 061](https://github.com/elsa-workflows/elsa-foundation/blob/e9dc08bb677e5f2712e0d9cc97eef0f23f20eb37/specs/061-runtime-activity-input-resolution/spec.md) remain superseded where they
model independently writable output slots or execution-local memory references. This decision
preserves only their durable-availability and deterministic-failure objectives. An activity still
completes with one atomic result; named outputs are read-only projections from that result.

## Decision

### 1. Keep output capture as an explicit engine-owned binding edge

An authored output capture is an explicit, inspectable edge from one named projection of an
activity's atomic result to a variable declaration. It is graph-visible through the authored node
and pinned executable even when Studio presents it inline in the activity inspector.

The edge is not:

- an independently writable activity-output slot;
- an activity-code or expression side effect;
- an ambient name-based variable write; or
- a second variable persistence route.

Publication applies the same type, representation, conversion, protection, and persistability gates
used by workflow-scope captures. Runtime reads only the committed completion projection selected by
the pinned edge.

### 2. Pin a declaration-relative variable target, not a concrete frame or overloaded `ValueId`

The executable target contract for a variable capture carries, at minimum:

- the target variable's stable reference key;
- the authored declaring scope identity, using the workflow-scope sentinel for the root frame; and
- an explicit variable-target kind so runtime does not infer variable semantics from a `ValueId`
  prefix or optional metadata.

The exact runtime type and serialized property names belong to the implementing specification, but
the semantic shape is a role-specific target such as
`RuntimeVariableWriteTarget(DeclaringScopeId, VariableKey)`.

Publication never pins a runtime frame ID, activation ID, activity execution ID, or iteration ID for
a container target. Those are runtime facts. A legacy workflow-root `ValueId` may remain readable
for already-published artifacts, but new container semantics must not encode a relative target into
an ambiguous string convention.

The target participates in executable inspection and the behavioral artifact fingerprint. Moving
the producing node outside the target's lexical visibility invalidates the authored edge rather
than silently rebinding it to a same-named variable.

### 3. Resolve the target through the producer invocation's visible causal lineage

When the producing activity completes successfully, runtime resolves the pinned declaration address
against the active variable frames visible to that concrete producer invocation:

1. The workflow-scope sentinel resolves only to that workflow execution's active root frame.
2. A container scope identity resolves only through the producer's structural ancestry and visible
   frame chain.
3. Resolution must yield exactly one active frame that owns the declared variable key.
4. A missing, closed, unrelated, sibling-only, multiply matched, or undeclared target fails
   deterministically.

Runtime must not scan all activity executions for a matching scope, select the globally latest
activation, or fall back to a same-named variable in another frame. Retries and resumptions retain
the logical invocation and its causal ancestry, so redelivery resolves the same semantic target or
observes that the completion was already committed.

This is the output-capture counterpart of the existing `Set` intrinsic's explicit scoped target
resolution. The implementation should share a role-appropriate frame-resolution primitive rather
than duplicate ancestry rules in each writer.

### 4. Commit the frame mutation atomically with the producing completion

After conversion and storage encoding, runtime applies the value to an immutable successor revision
of the resolved frame. The changed workflow state or container-owner activity state participates in
the same runtime checkpoint commit as:

- the producing invocation's successful completion;
- its atomic result and named projections;
- the authored outcome; and
- any other capture state owned by that completion.

A container-variable capture updates the canonical variable frame owned by the concrete container
activation. It does not create a `DurableValueState` row as a shadow variable store. Commits for one
workflow execution are totally ordered: its execution actor admits one command at a time, one drain
applies scheduler work items in turn, and checkpoint commits are fenced by the execution's ownership
token, so a stale owner's commit is refused and its work item is redone by the current owner. The
frame revision is a version counter that also refuses writes to a closed frame; it is not the
defense against concurrent mutation.

### 5. Enforce lexical and iteration safety at publication; warn about unordered captures

Publication accepts a container target only when the declaration is lexically visible from the
producing node and the target kind is writable:

- descendants may capture into a visible mutable ancestor container variable;
- sibling, descendant-only, or unrelated scopes are invalid targets;
- loop-owned current-item and index entries remain read-only under
  [ADR 0028](0028-loop-body-runs-in-a-per-iteration-variable-scope.md) and cannot be capture targets;
- a mutable loop-local declaration uses the normal container-frame model and receives the frame of
  the concrete visible activation;
- captures into the same shared frame variable whose order the definition does not fix produce a
  validation warning, not a refusal. For plain writes, the last successfully committed write wins;
  the warning names every writer and points the author to ordering the branches, separate variables,
  or one combining write after the join; and
- data leaving a structured scope still uses an explicit typed return, collection, selection,
  merge, or reduction. Capturing into an ancestor variable is an explicit state mutation, not an
  implicit scope-return mechanism.

Runtime repeats the visibility, ownership, declaration, active-frame, and revision checks as
defense in depth. Plain writes resolve by successful commit order, not by activity start order,
completion timestamps or completion-notification arrival order. This defines the winner within one
run; it does not guarantee the same winning write or final value across runs. A write based on an
earlier read of the same variable is a separate read-modify-write case; see the amendment below.

### 6. Expose only semantically eligible targets in authoring

Studio may remove the workflow-only restriction only after the backend target contract and
validation are available. The picker offers writable variables visible from the selected activity's
lexical position; it excludes read-only iteration entries. It may flag targets that static ordering
analysis warns about, but it does not hide them.

Existing invalid references remain visible in repair and diagnostic surfaces so moving a node does
not silently discard or retarget an authored decision.

## Alternatives considered

### Keep output capture workflow-scope-only permanently

This remains a valid product subset and the compatibility fallback, but it was rejected as the final
architecture because lexical container frames already provide a deterministic owner when resolution
is relative to the producer invocation.

### Pin one concrete container execution during publication

Rejected because concrete activations do not exist during publication and one declaration may
produce many valid runtime frames.

### Select the latest matching container execution at runtime

Rejected because completion order is not causal identity. The result would be nondeterministic under
parallelism, loops, retries, and resumptions and would violate ADR 0045.

### Store container captures as ordinary durable values

Rejected because it would create a second variable truth beside the canonical frame, lose lexical
liveness and close semantics, and require later reads to reconcile two stores.

### Lower every capture to a separately scheduled `Set` node

Rejected as the canonical representation. It would change graph topology, failure timing, and the
atomic completion boundary. Output capture remains a first-class visible binding edge whose frame
mutation uses the same scoped-write semantics as `Set` within the producing completion checkpoint.

## Consequences

- `RuntimeOutputCapture` needs a first-class destination contract capable of representing a relative
  variable target; `ValueId` and metadata alone are insufficient for new container semantics.
- The runtime output-capture projection must produce variable-write intents for root and container
  destinations, and checkpoint composition must be able to carry the changed frame owner in the
  producing completion commit.
- The scoped frame resolver should become a shared runtime primitive used by `Set` and output capture
  without exposing authored Design models to Runtime.
- Publication validation must add lexical visibility, writable-target and shadowing-address checks
  for capture edges, and draft validation must warn about unordered captures.
- Executable inspection and hashing must expose and fingerprint the relative target.
- Studio must filter by semantic eligibility rather than merely dropping `workflowScopeOnly`.
- Existing workflow-scope capture artifacts and behavior remain valid.

## Required implementation evidence

The implementing Speckit unit must cover:

- repeated activations of one container declaration without cross-instance writes;
- nested containers and explicit ancestor targeting;
- same-named shadowed variables addressed by stable scope and reference key;
- sequential loop iterations and parallel iterations;
- rejection of loop-owned read-only item/index targets;
- shared-ancestor parallel capture warning, with publication still succeeding;
- retry, resume, redelivery, stale-frame revision, and already-committed completion behavior;
- closed, invisible, sibling, missing, and undeclared frame failures;
- inline, explicit-null, and externalized encoded values without a shadow variable store;
- atomic completion-plus-frame mutation and unchanged workflow-root capture compatibility;
- executable inspection and behavioral-hash sensitivity; and
- Studio round-trip, target filtering, and invalid-reference repair behavior.

## Follow-up

- Plan and implement this decision as a focused Runtime Execution Seam Speckit unit.
- Reconcile the remaining useful test objectives from specs 060/061 without restoring their
  superseded active-output or memory-reference mechanisms.
- Update issue #1004 with the committed ADR/implementation links when the branch is published.

## Unordered-capture amendment (2026-10-23)

[Spec 266](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/266-capture-concurrency/spec.md) ([issue #3198](https://github.com/elsa-workflows/elsa-foundation/issues/3198))
builds the §5 check for captures. Review of that spec showed that refusing publication was the wrong
enforcement:

- One workflow execution never applies two writes at the same moment (see the amended §4). What §5
  called concurrent is two branches whose order the definition does not fix. The final value is the
  last commit, which is well defined, and the author can change the outcome by ordering the branches,
  using separate variables, or combining explicitly.
- Static analysis sees only declared writes: output captures and the Set, Merge and Reduce intrinsics.
  It cannot see script `setVariable`, C# activities writing through the execution context, writes
  inside sub-workflows and graph activities that depend on runtime input, or paths decided at run time.
  A refusal would promise a guarantee the engine cannot keep, while also refusing valid designs.
- Merge and Reduce currently overwrite exactly like Set, so they are not exempt.

Elsa provides guardrails and diagnostics; it does not restrict what the engineer builds. §5 therefore
warns, and "last commit wins" means the last successfully committed write wins for plain writes:
captures, and Set, Merge and Reduce as they work today. A write based on an earlier read of the same variable (a stale
read-modify-write) is not covered here; analysis A-2 and proposed ADR 0092
([#3411](https://github.com/elsa-workflows/elsa-foundation/pull/3411)) address its separate policy.
This amendment does not approve or implement that proposal. The same warning covers the intrinsic writes,
which draft validation previously refused. Each structure declares how its children relate in time,
so the warning does not depend on structure kinds the validator knows.

Making the actual run order visible is follow-up work: variable write history in inspection
([#3290](https://github.com/elsa-workflows/elsa-foundation/issues/3290)), a commit-ordered journal and
instance comparison ([#3291](https://github.com/elsa-workflows/elsa-foundation/issues/3291)), and a
runtime trace for overwrites the static analysis cannot see
([#3292](https://github.com/elsa-workflows/elsa-foundation/issues/3292)).
These remain separate commitments rather than prerequisites for this specification. Until delivered,
the warning can identify declared writers but does not supply that runtime inspection evidence.
Absence of a static warning does not establish that an execution is free of write conflicts.
