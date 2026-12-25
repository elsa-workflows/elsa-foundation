# Elsa.Activities.Primitives

Elsa's basic activities and the module feature that registers them. This runtime feature references no Design project.

Each activity is one class on `Elsa.Activities.Contracts`. `ActivitiesPrimitivesFeature` registers it with
`services.AddActivity<T>()`, which derives the descriptor that publication, validation and execution share.
`WriteLine` is the smallest example: one `[ActivityInput]` property and one `ExecuteAsync` method.

The feature also registers `ClrActivityActivator` for activities that have not moved to the public contract yet.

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
side-effect profile, so an entry can be written twice when its turn runs again. In Durable mode the step's attempt is committed before it runs.

## Named-event surface: `Event` and `PublishEvent`

The [Actor workflow execution guide](../../../../../website/docs/essentials/workflow-execution.md) describes the supported host behavior.
`Event` (`Elsa.Event`) is the named-event **receive** side: as a start trigger it registers a durable
`EventStimulus` binding at publish time; scheduled mid-flow (`CanStartWorkflow = false`) it suspends on the
same stimulus identity and completes when the event is raised. `EventStimulus` maps an event name to the
opaque `(StimulusType = "Event", StimulusHash = SHA-256 of the name)` routing pair — deliberately
cross-workflow (the collaboration key). A nonblank `Event.CorrelationId` is retained on a mid-flow Event wait;
a same-name delivery carrying that value resumes only matching opted-in waits. Null, empty, and whitespace-only
correlation leave the wait unscoped, preserving broadcast delivery.

`PublishEvent` (`Elsa.PublishEvent`, spec 135) is its **send** sibling. Its inputs are `EventName` (required),
`CorrelationId` (optional; narrows resume fan-in to waits retaining the same nonblank value, while null/blank
remains broadcast), and `Payload` (optional `JsonElement`). A correlated send starts no workflow, because starts
listen on the event name alone. The activity completes `Done` at once
and returns the event as a `Publication` effect. The kernel commits that effect with the step and delivers it after
the commit, so an event is never lost between the two. One send starts every published workflow that listens on the
name and resumes every waiting `Event` with that name. `IsLocalEvent` limits it to waits in the publishing run.

For Workflow Test Runs, this feature also contributes the scoped `Elsa.Event`
start driver (`event` mode) and active-wait driver (`event` mode). These
single-Test-Run paths share the event payload contract but remain distinct from
`PublishEvent`'s broadcast behavior. See the Runtime [trigger driver](../../../Workflows/Runtime/Core/Contracts/ITestRunTriggerDriver.cs)
and [wait driver](../../../Workflows/Runtime/Core/Contracts/ITestRunWaitDriver.cs) contracts.

The [Actor Flowchart event tests](../../../../tests/Workflows/Runtime/KernelHost/Tests/NativeEventFlowchartEntryTests.cs)
cover event entry through Flowchart.
