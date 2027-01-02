# Activity composition in Elsa Foundation

Local design record · 2 January 2027 · Innovation track

An author should be able to select a configured activity, see what it can do, and understand why it is allowed or refused in its current location. An activity developer should be able to supply that information once. Studio, ElsaScript and publication should get consistent answers for the same definition and host configuration.

## Roles

| Concept | Responsibility | Example |
| --- | --- | --- |
| Characteristic | Describes execution and defines how to combine evidence | May suspend |
| Behaviour | Exposes a verified callable contract | Cancel an outstanding subscription |
| Context | Supplies a capability to a descendant for a defined lifetime | Nearest reusable activity boundary |
| Requirement | Decides what a placement or child slot needs | This body must complete without suspension |

A Boolean declaration cannot implement cancellation. An activity being replay-safe says nothing about whether it suspends. Keep these questions independent.

## Definitions and declarations

Use a typed `Characteristic<TValue>` definition with a stable key, author-facing name, description and aggregation rule. Register definitions independently of the packages that contribute facts. Define one meaning for each key. Reject duplicate definitions. Use a new identity for an incompatible meaning and keep presentation text outside semantic identity.

The first implementation supports Boolean definitions. Simple declarations use attributes. A fluent declaration can inspect a configured occurrence, including known literals, without activating the activity or evaluating user expressions. Both forms produce the same rules. A provider with a configurable fact owns the whole decision for that activity version and characteristic. Duplicate declarations from that provider are errors. An expression that can legally evaluate to true is enough to establish a possible wait. Missing knowledge of the activity itself is a different case.

Consider non-Boolean types only with a real consumer at hand. A set of required permissions might use union. A useful duration estimate needs assumptions about sequential, parallel and exclusive execution, retries and loops. No general expression language for aggregation is needed for this proof.

## Authority comes before aggregation

Resolve claims **for one configured occurrence** before combining answers **across different occurrences**. Two providers disagreeing about the same Review is a conflict. A timer that can suspend and a log step that cannot are simply different steps.

1. The host binds an owner to an exact activity contract. The CLR host checks the activity type key, semantic version, source, stable catalog identities and canonical contract hash. A compatible runtime version alone cannot establish a design-time guarantee.
2. An owner declaration is authoritative even when its answer is Unknown. Reject external replacements, retain the rejection for inspection and skip their callbacks. The host may impose stricter policy.
3. For an undeclared characteristic, admit explicitly trusted extensions. An explicit selection must match a trusted provider, activity version and characteristic. A stale selection or an attempt to replace an owner is a configuration error.
4. Retain all admitted claims. A provider returning Unknown abstains. If no provider knows, report Unknown. Matching known claims agree. Opposite known claims produce a conflict with both providers and reasons. Registration order never selects the answer.
5. For Any, one Yes decides the result. For All, one No decides it. Otherwise unresolved evidence prevents a definitive answer. Keep disputes visible even when another occurrence decides the result. The report represents conflict separately from the Boolean answer.
6. Apply policy after analysis. A strict uninterrupted body accepts only a proven No for MaySuspend. It distinguishes a known possible wait, a dispute and missing evidence. A valid configuration with a disputed fact leaves unrelated work available. Save drafts and surface the diagnostic. Refuse publication only where a hard requirement cannot be satisfied.

A host selection creates a new analysis configuration. A trusted provider is a source of evidence, never a security boundary for loaded code. Production deployments should record the selected provider versions and policy identity with the evaluated definition. Revalidate on configuration changes before admitting new work. Preserve the recorded contract for active runs and report an unavailable implementation explicitly.

## Two views of one definition

Project authored children once through the existing structure handlers. Preserve version, occurrence path and containing slot. Placement visits every authored node. Execution analysis follows participating children. For a literal false condition, the Then branch cannot establish a timer for that run, but a misplaced Complete inside it still violates the workflow draft rule.

Context flows down from the nearest provider. Ordinary slots inherit. A child scope may add or shadow a provider, suppress a capability or start with a fresh context. Siblings retain their original scope. Independent runs start isolated. Mandatory host restrictions remain in force across boundaries. The placement tests exercise inheritance, shadowing and suppression. The graph fixture supplies the reusable boundary explicitly.

An ephemeral transaction cannot survive a three-day durable wait. Refuse such a placement when uninterrupted execution is required. A restorable resource needs a durable description and explicit reacquisition on resume. A durable logical context retains its state between visits. Recovery must preserve the identity of the current visit and avoid repeating entry side effects. These lifetime rules remain runtime design requirements.

## Author experience

Offer a read-only inspection panel on demand. Lead with the combined result. Expand a characteristic to see the activity's own declaration, contributing paths, source names and reasons. Link a path to the node or script span. Distinguish Unknown from Conflict. Show normal authors how to correct their workflow and direct provider selection to the host administrator. Keep rejected providers and detailed configuration diagnostics available to administrators.

Use the same result for a proposed placement, an existing node and publication against the same snapshot. Palette hints help discovery. Hard rules need independent enforcement. A catalog of display metadata and serialized evidence lets clients render unfamiliar characteristics without executing extension code. Treat diagnostic text as untrusted display text. Providers must avoid secrets in reasons. Production responses need access checks and redaction.

## Application to state machines

A state entry, exit or transition action may use ordinary activities subject to the slot's requirements. A competing trigger needs an executable subscription and cancellation contract. MaySuspend alone cannot prove that a trigger can be armed safely, cancelled or rearmed. Correlate contenders to the state visit. Commit one winning transition before running its effects, retire losing subscriptions, and ignore late completions for previous visits. Use a stable operation ID across retries of the same effect and a new ID on genuine re-entry. An external system must support idempotency or reconciliation to handle uncertain delivery. Cancellation cannot undo an effect already committed.

## Evidence boundary

The [opt-in design host](../../modules/Workflows/src/Design/Composition/README.md) connects registered CLR declarations, structure handlers and draft validation. The tests use real reconciliation descriptors and version factories, in-memory catalog storage and a separate partner assembly. The registered Complete validator uses the shared placement check when available and retains its previous traversal as a fallback.

Studio consumes the design-time report through the optional workflow-design capability. Runtime guarantees, state machine execution, publication enforcement and ElsaScript integration remain future work.

## Studio acceptance

An author selects an activity in the workflow or reusable activity designer and opens Execution alongside its existing properties. Show the effective answer first, then let the author follow a contributing branch and inspect its source. Use the existing inspector tabs and [Studio controls](../../studio/docs/module-ui.md). Preserve edits, selection and read-only state. Recheck a changed condition without saving or executing. Never show a previous selection's report while loading. Hide the tab without the host capability. Explain missing evidence and provider conflicts separately and offer a retry after a transient failure. Check keyboard navigation, narrow layouts and both themes. This surface explains execution characteristics only. Placement errors remain in draft validation.
