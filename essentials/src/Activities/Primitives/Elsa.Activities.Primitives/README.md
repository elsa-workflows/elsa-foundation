# Elsa.Activities.Primitives

Primitive hand-written activities and the transient CLR activation implementation. This runtime feature
references no Design project.

`ActivitiesPrimitivesFeature` registers `ClrActivityActivator` as `IActivityActivator`. For each invocation
attempt the activator resolves the canonical type alias from `ClrActivityDescriptor`, creates an owned DI
scope bound to the partition of the scope it activates in, uses `ActivatorUtilities` so activity authors can
use constructor injection, constructs a fresh CLR instance, and hydrates its plain `[ActivityInput]`
properties from the committed input snapshot. The activation lease disposes both the activity and its scope.

`WriteLine` is the minimal shipped example: a plain annotated `string Text` property and one atomic
`ActivityUnit` result. It contains no argument wrapper or activity-owned value address.

## `Log`

`Log` writes one entry to the host's logging through `ILoggerFactory` (spec 1254). Its inputs are all optional:

| Input | Default | Meaning |
|---|---|---|
| `message` | `""` | The message. With arguments it is a template: `Acme order {OrderId}`. |
| `level` | `Information` | Trace, Debug, Information, Warning, Error or Critical. |
| `category` | `Process` | The logger category. The host's logging configuration routes and filters on it. |
| `arguments` | none | Values for the placeholders: a list fills them by position, an object by name. Without arguments the message is written as it is, braces included. |
| `attributes` | none | Key/value pairs written as a logging scope around the entry. The step adds `WorkflowInstanceId`. |

Where an entry goes is the host's concern: there are no named sinks. A step completes with `Done` also when writing
fails; the failure is reported at Error on the category `Elsa.Activities.Primitives.Activities.Log`, without the
entry's content. A host without logging writes nothing. The step is not background-safe and keeps the default
side-effect profile, so an entry can be written twice when its turn runs again. A kernel host runs it as an installed
activity: the kernel catalog has no Log of its own. In Durable mode the step's attempt is committed before it runs.

## Named-event surface: `Event` and `PublishEvent`

The [Actor workflow execution guide](../../../../../website/docs/essentials/workflow-execution.md) describes the supported host behavior.
The following CLR implementation uses classic activity execution and checkpoint staging.

`Event` (`Elsa.Event`) is the named-event **receive** side: as a start trigger it registers a durable
`EventStimulus` binding at publish time; scheduled mid-flow (`CanStartWorkflow = false`) it suspends on the
same stimulus identity and completes when the event is raised. `EventStimulus` maps an event name to the
opaque `(StimulusType = "Event", StimulusHash = SHA-256 of the name)` routing pair — deliberately
cross-workflow (the collaboration key). A nonblank `Event.CorrelationId` is retained on a mid-flow Event wait;
a same-name delivery carrying that value resumes only matching opted-in waits. Null, empty, and whitespace-only
correlation leave the wait unscoped, preserving broadcast delivery.

`PublishEvent` (`Elsa.PublishEvent`, spec 135) is its **send** sibling. Its inputs are `EventName` (required),
`CorrelationId` (optional; narrows resume fan-in to waits retaining the same nonblank value, while null/blank
remains broadcast), and `Payload` (optional `JsonElement`). Correlation never filters the published message-start
fan-out, and BPMN-specific correlation authoring remains a separate concern. Execution is **durable-first**: it
never calls the stimulus router in-line. It validates the name and stages a typed `PublishStimulusRequest` on the
activity's own commit through `IPublishStimulusStager`, then completes `Done` immediately (fire-and-continue). The invocation-keyed
`PublishStimulusStagingBuffer` (registered as both the activity-facing stager and the engine-facing
`IPublishStimulusStagingAccessor` the invoke handler drains) builds a `PublishStimulusIntentKind` post-commit
intent carrying the shared `Event` stimulus identity. After the checkpoint commits, `PublishStimulusExecutor`
routes the verified physical source and its saved recipient cohort via `IStimulusRouter.RouteSourceAsync` — so one send both starts every published
message-start workflow listening on the name and resumes every parked same-name catch — with the outbox's
retry/poison discipline. The staging seam mirrors the DispatchWorkflow stager's layering exactly but is
publish-typed (it takes the send's facets, never a raw intent), so an activity cannot forge an arbitrary
post-commit intent kind through it.

For Workflow Test Runs, this feature also contributes the scoped `Elsa.Event`
start driver (`event` mode) and active-wait driver (`event` mode). These
single-Test-Run paths share the event payload contract but remain distinct from
`PublishEvent`'s broadcast behavior. See the Runtime [trigger driver](../../../Workflows/Runtime/Core/Contracts/ITestRunTriggerDriver.cs)
and [wait driver](../../../Workflows/Runtime/Core/Contracts/ITestRunWaitDriver.cs) contracts.

The [classic PublishEvent tests](https://github.com/elsa-workflows/elsa-foundation/blob/ef70e5acd7fa8b07cfad4a6c0ca9a229a039f20a/essentials/tests/Activities/Runtime/Tests/PublishEventTests.cs)
cover the original staging and deferred delivery. The [Actor Flowchart event tests](../../../../tests/Workflows/Runtime/KernelHost/Tests/NativeEventFlowchartEntryTests.cs)
cover current event entry through Flowchart.

## Classic publication history contributions

`ActivitiesPrimitivesFeature` contributes its private phase1900 publication-history enricher before Runtime capture and its scoped `PublishStimulusExecutor`. It supplies safe facts and an immutable outgoing event/run/outbox pointer only when the pinned policy supports the full publication vocabulary. Incoming event causation and outgoing source identity remain distinct. Older policies and unstamped work retain their existing identity.

New admission advertises publication history only when the actual selected input/capture/committer, native saved-source router, start/resume transports and observation handler/read-write pair qualify. Merely registering compatible data stores or a source-kind declaration is insufficient. Interface defaults and original constructors remain unqualified. Complete native source/subscription/current-claim/scope checks still precede diagnostic handoff; no history pointer grants admission authority.

The handler reopens the actual physical source and native owner before recording one attempt and a separate closed routing disposition for that invocation. Saved start/resume commands carry the exact cause without enabling target history retrospectively. Uncertain observation writes retry the same event once, never the routing effect; primary and observation failures retain both causes. Current subscription publication retains its existing immediate durable boundary, while prior-protocol coalescing preserves the original logical source inventory.

See the [classic Runtime extension catalog](https://github.com/elsa-workflows/elsa-foundation/blob/aea76c0b38f18e8037050ea53cef20995ec69a03/essentials/src/Workflows/Runtime/Elsa.Workflows.Runtime/EXTENSION_POINTS.md#qualified-publication-and-receiver-history-3849) for shared contracts and Spec1211 research for exact owning-project qualification and remaining delivery gates.
