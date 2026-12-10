# ADR change proposal for spec 1255

**Status**: accepted (2026-12-08). The architect approved the amendments on the pull request that carried this file
([approval](https://github.com/elsa-workflows/elsa-foundation/pull/6637#issuecomment-7512343155)). The text below is the proposal as
it was made; the ADRs hold the accepted text.

**Needed by**: [spec 1255](spec.md) FR-007, which is built on it.

## The problem

A `DispatchWorkflow` whose target is an expression chooses the child executable when the step runs. The step's
checkpoint commits a dispatch record that names that exact executable. The child is started afterwards, by delivery of
the start intent.

Example. A step resolves `acme-handle-order` to version 3 and commits. Before the child start is delivered, an
operator publishes version 4. Version 3's source reference is retired.

Two accepted decisions then leave version 3 without cover:

- **Start authority (ADR 0043).** A fresh start needs the serving publication. A child that is no longer published
  can be started only through its parent's dependency edge (spec 097, research decision 6). A computed target has no
  edge, so the start of version 3 is refused.
- **Lifetime (ADR 0040).** An executable is kept by a live source reference or a retained workflow-execution record,
  and their dependency closures. Version 3 has neither until its child execution exists, so collection may remove it.

For a literal target neither gap exists: the parent's dependency edge gives both.

## Proposed amendment to ADR 0043

Add, after the standalone ingress amendment of 2026-11-06:

> Run-time dispatch amendment (proposed). A `DispatchWorkflow` whose target is resolved when the step runs selects
> the definition's serving publication at that moment, among the publications of the parent execution's tenant and
> those without a tenant, under the eligibility check publication applies to a literal target. The parent checkpoint
> that commits the dispatch record captures the exact executable and its source provenance. That committed record is
> scoped retained start authority for that exact dispatched child and nothing else, while the record has not ended.
> Later slot replacement or unpublication stops new selections of that executable and does not erase the committed
> responsibility. Delivery and retry cannot select another publication. The host start-deny policy still applies to
> the start. The start authority of fresh starts and of literal-target dispatches is unchanged.

The ADR carries this text with an example and a link to the spec.

This applies to a dispatch the rule the 2026-11-06 amendment gave to accepted trigger work: authority captured while
it holds, kept for exactly the admitted work.

## Proposed amendment to ADR 0040

Add a third root set to the decision:

> 3. artifact IDs named by workflow-dispatch records whose status is `Pending` or `Started`.
>
> Once the child execution exists, its own execution record is a root as well (set 2). A dispatch that reaches a
> terminal status, `DispatchFailed` included, releases this root. The distinct pinned-artifact query covers this set
> with the same provider efficiency requirement.

The runtime already applies this root (`IWorkflowDispatchRetentionRootStore`); the amendment records it in the
decision. The window is short in normal operation (commit to delivery) and unbounded during an outage, which is why
creation grace alone does not cover it.

One gap stays open and is stated in the amendment: the dispatch record is written by the parent's checkpoint, which
takes root-write leases for the parent's closure only. An executable chosen at run time is not in that closure, so
between the step's resolution and its commit nothing fences it against collection. For that, its publication must be
retired, the creation grace must have passed and a sweep must run, all inside one step's run. The result is a
`DispatchFailed` dispatch, never another version. Closing it means leasing the chosen executable's closure in the
checkpoint commit stores.

## If this is not approved

The pull request does not merge as it is. The alternative is to drop the `CommittedDispatch` authority and make the
child start of a computed target an ordinary start: when the chosen executable is no longer the serving publication at
child start, the dispatch ends as `DispatchFailed`, and an awaited parent takes that outcome. That is a defined
result, but it makes a republish of the target race with dispatches in flight, which a literal target never does.
