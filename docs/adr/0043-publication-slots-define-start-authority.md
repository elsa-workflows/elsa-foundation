# Publication Slots Define Start Authority

Status: accepted (2026-07-13)

Ownership amendment (2026-09-04): the start-authority semantics in this decision remain accepted, but
the ledger is now Runtime-owned as `IWorkflowActivationAuthority`. Publishing owns lifecycle commands
and publication records and reaches the ledger through `IWorkflowActivationCoordinator`; it does not
own or persist a parallel publication-slot authority.

Deletion amendment (2026-12-30, [#7807](https://github.com/elsa-workflows/elsa-foundation/pull/7807)). **Status: proposed, waits for the owner's decision.** Soft-deleting a definition
unpublishes it. Before, the HTTP routes, timers and event triggers of a deleted workflow kept starting runs, while the
workflow was no longer visible in Studio, and its route stayed taken for others. Design commits the deletion first and
Publishing unpublishes afterwards under the definition's lock, so a refused deletion takes nothing out of service. Shell start
repeats the unpublish when a process stopped in between. Runs in progress keep their artifact and finish.

Standalone ingress amendment (2026-11-06, #3582). **Status: accepted for scoped implementation after bounded M0 design review under the owner's delivery authorization.**
The owner authorized standalone trigger delivery on 5 November and selected serving-slot following,
retained accepted work, configurable async HTTP admission and resource-owned invocation grants in
the feature's [decision record](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1217-standalone-triggers/spec.md). This amendment records
the necessary authority extension; it does not accept the separate October convergence amendment below.

- An independently authored trigger resource may own one normalized HTTP ingress reservation in the
  same exclusive namespace as embedded publication endpoints. Several downstream subscriptions do
  not create several endpoint or response owners. Resource activation and embedded publication must
  reject conflicting reservations in both directions at their protected ownership boundary.
- That reservation, resource enable state and invocation grant permit intake only. Fresh subscriber
  starts still require the selected logical definition's serving publication slot. Native and genuine
  supported model publications use the existing Runtime slot ledger and trusted source provenance;
  no trigger-specific serving ledger or fake native material grants model start authority.
- A successful durable intake captures the exact eligible publication/material, normalized declared
  inputs, subscription/configuration/grant revisions and independent recipient identity while their
  authority still holds. The normal Runtime delivery/retention composition commits responsibility for
  those captures before acknowledging acceptance. Workflow-origin Events retain their real checkpoint
  source; true external ingress has an explicit source family, without an invented publisher workflow.
- Accepted captures are scoped retained start authority for that exact admitted work. Later slot
  replacement, unpublication, trigger/subscription pause, deletion or grant revocation stops fresh
  admission and does not erase that responsibility. Retry cannot reselect another publication or
  reevaluate inputs. Explicit cancel-pending competes with durable dispatch commitment; commitment
  is distinguished from actual queue acceptance, execution start/completion and HTTP response delivery.
- Shared-resource invocation authority continues independently of its creating user's membership.
  Authorized managers grant/revoke it under ordinary target and tenant policies. Creator attribution
  is audit history, never a stored user credential or a substitute publication authority.

The extension preserves the existing checkpoint-intent, embedded-trigger, bookmark and publication
contracts. In particular it does not change the agreed expression/binding/serialization semantics or
the meaning of existing saved workflow-source authority. Unknown source/model profiles refuse before
effects, and a composition unable to commit/retain the promised work cannot advertise durable intake.
Concrete source, recipient, cancellation and model protocols are defined by
[spec 1217's contracts](https://github.com/elsa-workflows/elsa-foundation/tree/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1217-standalone-triggers/contracts). Implementation and acceptance
evidence must be recorded on #3582 and its PR; this design acceptance is not delivery evidence or
multi-architect ratification of provisional constitution sections. The separate October amendment
keeps its stated proposed status.

Run-time dispatch amendment (spec 1255). **Status: accepted (2026-12-08), approved by the architect:
[approval](https://github.com/elsa-workflows/elsa-foundation/pull/6637#issuecomment-7512343155).** A `DispatchWorkflow` whose target is resolved when the step runs selects the
definition's serving publication at that moment, among the publications of the parent execution's tenant and those
without a tenant, under the eligibility check publication applies to a literal target. The parent checkpoint that
commits the dispatch record captures the exact executable and its source provenance. That committed record is scoped
retained start authority for that exact dispatched child and nothing else, while the record has not ended. Later slot
replacement or unpublication stops new selections of that executable and does not erase the committed
responsibility. Delivery and retry cannot select another publication. The host start-deny policy still applies to
the start. The start authority of fresh starts and of literal-target dispatches is unchanged. Example: a step resolves `acme-handle-order` to
version 3 and commits; version 4 is published before the child start is delivered; the child starts on version 3,
and the next run of the step selects version 4. This applies to a dispatch the rule the 2026-11-06 amendment gave to
accepted trigger work: authority captured while it holds, kept for exactly the admitted work. Requirements are in
[spec 1255](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1255-dispatch-computed-target/spec.md) FR-004 to FR-008.

Convergence amendment (2026-10-01, #2193; revised for #2230). **Status: proposed, awaiting owner acceptance.** The
durable projection intents described under "Projection intent makes cross-store activation durable" were never wired
into the coordinator-based activation path, and their reconciler, contract and table were removed. Projections follow the slot through
`IWorkflowActivationCoordinator` instead, which moves a slot only through `IWorkflowActivationSwitch`. Each switch
operation is one commit of the backend that owns the slot and its serving projections: one `RuntimeDbContext`
transaction, or the in-memory stores' locks held together. Activation moves the slot by compare-and-swap, switches the
trigger and recurring projections over, and retires the replaced activation's source reference; a refusal, or a
projection that cannot switch, writes nothing. A process that dies at any point therefore leaves the slot and what
serves agreeing, and Invariant 3 holds immediately, across a crash too. The slot and its serving projections must come
from one backend; shell start refuses a composition that places them in different backends, because no switch could
commit them together. The commit is the point of no return: a cancellation after it does not undo it, and only a trigger
observer's failure reverts it, in one commit that undoes the caller's own transition and only while the slot still
stands where that transition left it. A call that stops short of its own switch discards its activation, which is
refused while the activation serves. Candidates that share an activation id, as two nodes reconciling one mounted set do
(#2251), share its projections, so Invariant 6 holds for the one that loses: it keeps the winner's projections and
reports `AlreadyActive`. Unpublish empties the slot in one commit with the projections of the activation that serves
it. A slot whose activation does not serve (its projection is missing, replaced or not switched on), which only a fault
or a manual change leaves, is reported with how to clear it. Slots that a version before #2230 left on its way to
serving are not repaired: no such slot exists in a 4.0 database. Publishing's publication records follow the slot (#2223), outside that commit:
`IPublicationActivator.CompleteAsync` marks the publication the slot names active once it serves, and retires the
publications whose references the runtime retired. It runs before every publication, on a same-version republish that
finds the record behind, and in its own shell-start pass, so Invariant 2 holds in the records eventually too, and the
records never decide serving. One transition there is not a clearing of a retirement: a publication a failed replacement
handed the slot back to is `Retired` while the slot names it again, and completion marks that record `Active` once it
serves. This is a controlled lifecycle transition, not the restoration the Decision section forbids: it applies only to
the record the slot itself names, only while the slot names it, and it never revives a record the slot does not name, so
Restore keeps its own authority transition. A completion that finds the slot moved on after the mark retires the record
again. A candidate the coordinator answers `AlreadyActive` for through another publication's activation (a same-version
publish that lost a race) is never journaled active, because no source reference was minted for it: it is recorded
`Failed`, and the request is answered with the publication the slot names once that record is `Active` (#2252).

Related decisions: ADR 0038 (content-addressed executable identity), ADR 0039 (layout on source
references), and ADR 0040 (reference- and execution-derived artifact lifetime).
Plan of record: `specs/220-domain-owned-apis/`.

## Context

Publishing currently appends a Published source reference and indexes trigger bindings for each
publish. If an HTTP-triggered workflow is published at `/foo`, edited to `/bar`, and published
again, both artifacts can remain eligible to start new executions. Elsa needs that side-by-side
behavior, but making it the implicit result of ordinary publishing is surprising and unsafe.

Artifact identity cannot express publication intent. Executables are immutable and content-addressed,
so two publications may intentionally share an artifact while differing in lifecycle, slot, policy, or
serving state. A source reference records provenance and retention but is not by itself a sufficient
authority for accepting new work. Trigger bindings, schedules, and in-memory HTTP route tables are
serving projections; allowing any of them to become independent authority permits partial failures and
restart drift.

Publishing also crosses stores that may not share one transaction. Compilation, source-reference
creation, trigger indexing, recurring-schedule projection, and HTTP route projection can fail at
different points. A replacement must never disable the current publication because preparation of its
candidate failed, and a successful response must not conceal a partially activated candidate.

## Decision

### A publication slot is the sole start authority

Runtime owns a `WorkflowActivationSlot` identified by `(WorkflowDefinitionId, SlotName)`. Publishing
addresses it through `IWorkflowActivationCoordinator` and retains the corresponding `PublicationRecord`.
A slot selects zero or one active publication. Only the publication selected by an authoritative slot may
contribute trigger bindings or recurring-start schedules visible to new-start routing.

Neither an executable artifact, a source reference, a trigger binding, a schedule, nor an in-memory
route independently grants start authority. They carry or project the publication identity selected
by the slot.

A publication record has a unique publication ID even when it reuses an existing content-addressed
artifact. It records the target slot, Design version, artifact, source reference, expected slot
revision, lifecycle status, and audit timestamps. Publication history remains append-only except for
controlled lifecycle transitions.

### Default publication replaces; named slots coexist explicitly

Every workflow definition has the conventional slot name `default`. An ordinary publish request with
no explicit slot resolves to the default slot and replaces its current authority.

Publishing side by side requires an explicit, meaningful named slot. Distinct named slots may remain
active for the same definition when their trigger claims satisfy cardinality rules. Implementations do
not generate an implicit side-by-side slot name, and repeated ordinary publishes do not accumulate
unnamed active publications.

Soft-deleting a Design definition also unpublishes it from every slot, and a soft-deleted definition
cannot be published. Restoring it changes no slot: it starts again once someone publishes it. (Until the
amendment of 2026-12-30, deletion left the slots as they were.)

### Policy resolution is deterministic

Publishing resolves intent in this precedence order:

```text
explicit publish request > per-workflow publication policy > host publication policy
```

The safe host default is replacement of the `default` slot. A per-workflow policy may require an
explicit slot or select another declared default, but it cannot silently turn an ordinary publish into
unlabelled coexistence. The resolved action, slot, and policy source are returned by preflight so a
management client can display the actual effect before confirmation.

### Trigger providers declare cardinality

Every start-trigger provider declares one of:

- `Exclusive`: one authoritative publication in a shell may claim the normalized stimulus identity.
- `FanOut`: multiple authoritative publications may intentionally receive the same stimulus.

HTTP endpoint triggers are Exclusive. Event and timer providers may declare FanOut when their delivery
semantics support it.

Preflight derives publication-scoped trigger claims and reports added, removed, retained, and
conflicting claims. An Exclusive candidate is checked against all other authoritative slots in the
active shell. The only excluded claimant is the old publication being replaced in the candidate's own
slot. Sharing a workflow definition or executable artifact is not an exemption.

Trigger bindings and recurring schedules carry `PublicationId` and `SlotId`. Their identities and
store operations are publication-scoped so two named slots may point to the same artifact without
collapsing into one lifecycle.

### Activation is prepared first and committed with compare-and-swap

Publishing performs a replacement in this order:

1. Resolve policy and target slot.
2. Compile and validate the candidate executable.
3. Derive claims and preflight conflicts against current authoritative slots.
4. Save or reuse the immutable artifact in a staged, creation-grace-protected state.
5. Prepare every required serving projection without exposing it to routing.
6. Compare-and-swap the slot using the revision observed by the attempt.
7. As one logical activation, select the candidate, create its live Published source reference, retire
   the replaced publication and reference, and switch serving projection visibility.

Every successful activation or unpublish increments the slot revision. Concurrent attempts from the
same observed revision have at most one winner. Conflict validation is repeated or protected inside
the activation boundary so concurrent Exclusive claims cannot both activate after passing stale
preflight reads.

If compilation, validation, preparation, activation, or compare-and-swap fails, the old publication
remains authoritative and its serving projections remain active. A failed candidate is recorded as
failed or cleaned up; it never partially displaces the current authority.

Unpublish clears slot authority and retires its publication through the same revisioned transition.
Restore is a new authority transition: it rechecks artifact availability, policy, trigger conflicts,
and projection preparation before compare-and-swap. It is not implemented by merely clearing a
retirement timestamp.

### Projection intent makes cross-store activation durable

*Superseded in mechanism by the proposed 2026-10-01 convergence amendment above; the requirement that projections
converge toward the slot and never override it stands, and since #2230 the final compare-and-swap and the visibility
switch are one commit.*

When the Runtime activation authority and every serving projection cannot share a transaction, Publishing records
durable `PublicationProjectionIntent` entries. An intent identifies the publication, projection kind,
operation, delivery status, and bounded retry diagnostics.

Intent delivery is idempotent by publication, projection kind, and operation, and is safe to replay
after process restart. Prepared candidate projections remain invisible. Until every required
preparation succeeds, the candidate is `PendingProjection` and the prior slot publication remains
authoritative. The API may report pending status; it must not report successful activation early.

The final slot compare-and-swap and the visibility switch must be atomic from a workflow starter's
perspective. A reconciler repairs or removes orphaned prepared projections and converges delivered
intent with slot authority. Projections always converge toward the slot; they never override it.

### Source references record publication provenance and lifetime

A Published `WorkflowExecutableSourceReference` carries its `PublicationId` and `SlotId`. It is live
publication provenance only while it is not retired and its publication is active. Publishing owns
creation, retirement, and restoration of these references. Runtime may expose them as read-only
executable provenance.

TestRun references remain outside publication slots: they identify a persisted Design version or
draft snapshot, expire according to test-run policy, and do not grant production start authority.

Retiring or replacing a publication does not delete its executable. Existing workflow executions
continue with their pinned artifact. In accordance with ADR 0040, garbage collection retains the
union of artifacts named by live source references and artifacts pinned by retained workflow
execution records. Completed, faulted, suspended, canceled, and running executions protect their
artifact for as long as their execution record is retained.

## Invariants

1. A `(WorkflowDefinitionId, SlotName)` pair identifies exactly one slot.
2. A slot selects zero or one active publication, and a publication is active in at most one slot.
3. Only the selected active publication contributes new-start routing projections. The slot transition and the
   projection switch commit together (#2230), so this holds immediately, across a process crash too.
4. Ordinary publishing replaces `default`; intentional coexistence uses explicit named slots.
5. An Exclusive stimulus has at most one authoritative claimant per shell; FanOut claims may coexist.
6. A failed or losing candidate leaves prior slot authority and serving behavior unchanged.
7. Publication identity and lifecycle never change immutable artifact identity.
8. Source references and serving projections reflect slot authority; they do not create authority.
9. A soft-deleted definition has no active publication, except between the commit of its deletion and the unpublish that
   follows it. Restoring the definition does not publish it.
10. Replaced publications do not affect executions already pinned to their artifact.

## Considered Options

- **Keep append-only publishing as the default.** Rejected because ordinary edits unintentionally
  preserve old triggers and make publication intent implicit.
- **Delete the old executable during replacement.** Rejected because artifacts may be shared and
  retained executions must continue to resume and remain inspectable.
- **Use artifact or definition identity as authority.** Rejected because neither distinguishes named
  publication intent, especially when content-addressed artifacts are reused.
- **Best-effort index the candidate and retire the old publication afterward.** Rejected because
  failure exposes duplicate, missing, or partially switched routing.
- **Make every trigger Exclusive.** Rejected because event and timer providers may intentionally
  support deterministic fan-out.
- **Require a distributed transaction across all projections.** Rejected as a universal requirement
  because supported providers may span transactional boundaries; durable intent and reconciliation
  preserve the invariant without imposing one storage technology. The proposed convergence amendment
  (#2230) asks less than that: the slot and its own serving projections commit together within the one
  backend that owns them, and a composition that splits them across backends is refused. The HTTP
  route table and other observer-fed caches stay outside that commit and converge on their own.
- **Let serving read the slot, so a projection serves only the activation the slot names** (#2230). Rejected
  for the convergence amendment. Every trigger lookup, recurring-schedule claim and route-convergence check
  would read the slot as well, and the in-memory projection stores would depend on the slot authority. It
  would also close only the window between the slot and its projections, leaving open the windows between
  them and the source references and between a failed call's compensation and a concurrent call, which the
  one-commit switch closes as well.

## Consequences

Ordinary Elsa publishing regains intuitive replacement semantics while explicitly supporting the
long-requested side-by-side scenario. Studio and other supported clients must preflight publication,
show the resolved slot/action, require a name for coexistence, and surface Pending or Failed states.

Runtime gains the durable activation-slot model and compare-and-swap persistence. Publishing gains
publication, policy, and trigger-claim models. Trigger and schedule stores gain
publication-scoped operations, and providers must declare cardinality. Runtime persistence providers
need unique slot identities and revisioned writes; Publishing persistence providers need versioned,
restart-safe publication processing.

The activation path is more involved than append-only indexing, and temporarily prepared artifacts or
projections may require reconciliation cleanup. In return, there is one auditable source of truth for
which executable may start new work, concurrent publishers have a deterministic winner, partial
failure cannot silently displace production behavior, and old executions remain safe.
