# Designer definitions on the engine

How a workflow designed in Studio and published through the definitions API runs on the engine. This is
K10's definitions-to-engine path in the [program plan](../program-goals/clean-slate-kernel.md#milestones), the gap 1 the
[GA test drive](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/ga-test-drive-2026-11-24/core-preview-map.md#summary) found. Part of
[#4229](https://github.com/elsa-workflows/elsa-foundation/issues/4229).

## Owner decisions, 25 November 2026

[Recorded on #4229](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7153650829) and in the [decision register](decisions.md#owner-decisions-on-definitions-on-the-engine-25-november).

1. **An engine coordinator.** On an engine host, an engine implementation of `IWorkflowActivationCoordinator` replaces the
   old core's. It owns the slot switch, maps the compiled executable to a Native workflow, updates the engine's
   registry, routes and schedules, and serves it. The alternative was an observer on the old coordinator. It was
   smaller, but it would have built on the old core's runtime, which the K13 switch removes. The old core's coordinator
   has since been deleted; the engine's is the only one, and a shell that publishes without it does not start.
2. **Host-evaluated expressions, JavaScript and Liquid.** One Native binding kind holds an expression that the host
   evaluates: the existing portable expression evaluator, with the expression's compiled parameters resolved from the
   Native scope. The alternative was JavaScript only, with Liquid in 1.x.

## What stays as it is

- **Design and publishing.** Studio, the definitions API, drafts and versions are unchanged. So are the publish
  handler (`PublishWorkflowRequestHandler`), the compiler (`WorkflowExecutableCompiler`, which produces a
  `WorkflowExecutable`), the executable store and the publication journal (`PublicationActivator`).
  - The handler stores the executable before it activates it. So a publish the engine refuses leaves a stored
    executable behind, unused, as on the old core.
  - The publication preflight (`WorkflowPublicationPreflightReader`, a sealed class) extracts the old core's triggers
    through `IWorkflowTriggerBindingExtractor` and compares them with the old trigger index. An engine host replaces
    that extractor with one that reports no old-core triggers, so the preflight checks only the slot and its policy.
    A test run (`WorkflowTestRunStarter`) reads the same extractor, so on an engine host it sees no
    old-core triggers either; test runs on the engine are outside this path.
    The engine's own route and schedule checks run in the coordinator (step 2 below). The handler's short-cut for an
    unchanged republish still answers from the slot.
- **Publication slots.** ADR 0043's slots, kept by [ADR 0099](../adr/0099-clean-slate-execution-kernel.md), stay
  unchanged: the slot authority (`IWorkflowActivationAuthority`) and the switch that commits a slot with its serving
  projections (`IWorkflowActivationSwitch`). The engine coordinator moves slots through the same switch and keeps its
  invariant: the activation a slot names serves, and nothing else does.
  - The switch requires an activation to be prepared in each projection store it is composed with: the trigger
    bindings and the recurring schedules. So the engine coordinator composes those stores and prepares an empty
    projection in each. The engine's own serving state is its registry, routes and schedules (below).

The in-memory and EF implementations of the slot authority, the switch, the projection stores and the executable store
ship today in the old core's runtime and persistence packages. The engine uses them through their contracts. Moving
them into packages of their own is K14 cleanup.

## The engine coordinator's duties

The switch does the compare-and-swap, and makes a source reference live exactly while the slot names its activation. The
coordinator does the rest:
- mints or resumes the activation's source reference, which is not live before the switch;
- runs each sequence under a root-write lease, which fences the artifact's closure from reference garbage collection;
- enforces the activation channel policy (`ChannelNotAllowed`);
- answers the publish of the version and layout a slot already serves as `AlreadyActive`;
- checks that the slot serves (`EnsureServingAsync`, which the activator calls before every activation);
- discards an activation that fails before the switch (`TryDiscardAsync`), and reverts one that fails after it
  (`TryRevertAsync`).

It refuses `ActivateMaterialAsync` and `DeactivateMaterialAsync`, as the interface's defaults do: model material
(BPMN) is outside release 1.

## The flow

```mermaid
sequenceDiagram
    participant Studio
    participant Publish as Publish handler
    participant Engine as Engine coordinator
    participant Switch as Slot switch
    participant Host as Engine host
    Studio->>Publish: publish a version
    Publish->>Publish: compile WorkflowExecutable, store it, preflight the slot
    Publish->>Engine: ActivateAsync(executable, slot)
    Engine->>Engine: map to a Native workflow (refuse unsupported, naming the node)
    Engine->>Engine: check routes and schedules against the serving set
    Engine->>Switch: move the slot (empty projections), under a root-write lease
    Engine->>Host: serve: registry, routes, schedules
```

1. **Map, first.** `NativeExecutableMapper` turns the `WorkflowExecutable` into a `Elsa.Workflows.Engine.Model.Workflow`. It runs
   before the coordinator mints a reference or takes a lease, so a refusal leaves nothing to discard. A refusal fails
   the activation at a new step with the code `activity-unsupported` or `binding-unsupported`, and the node and input in
   its diagnostic. The publish answers with it and the slot does not move. This is the K10 case "publishing a
   definition with `CompensationScope` is refused with the node named". The mapping rules are below.
2. **Check.** The coordinator builds `HttpRoutes` and `NativeSchedules` over the serving set, with the candidate in
   place of what its slot serves now. So a route conflict, or a Timer away from a start position, refuses the publish,
   as the old core refuses such claims at publish.
3. **Switch.** The slot moves through `IWorkflowActivationSwitch`, with empty projections, under the root-write lease.
4. **Serve.** After the commit, the engine host updates what serves:
   - it adds the workflow to the engine's registry, a host singleton the shells share;
   - it rebuilds the route table from the serving set;
   - it checks that each schedule of the workflow has its active claim. The switch committed the claim and the
     schedule's control with the slot; the host's schedule owner sets the schedule from that control.

   A failure here reverts the switch.
5. **Deactivate.** The coordinator moves the slot off and removes the workflow from the serving set. The switch
   releases each schedule's claim, and the schedule owner stops the schedule.
6. **Ensure serving.** The slot authority lists slots by definition only. So a process that starts reads the
   publication journal's active records, finds each slot and the executable it names, and maps it into the registry.
   `EnsureServingAsync` does the same for one slot when its artifact is missing from the registry, as it is after a
   restart.

## The serving set and versions

- **The registry** holds every artifact that may still run: the one each slot serves, and the ones instances started
  on. A Native workflow's id is the executable's artifact id. An instance keeps the artifact it started on; instances
  that should move to a new version use the migration path. Retiring an artifact from the registry once no instance
  runs it is follow-up work.
- **The serving set** is the artifact each active slot names. Routes and schedules are built from the serving set
  only, so a republished HTTP workflow replaces its route instead of conflicting with its previous artifact's.
- **Schedules** are keyed by definition and node, not by artifact: the schedule actor's key is
  `schedule:{definitionId}:{node}`, and so is its start key. A republish hands the schedule's control to the new
  artifact, and the schedule owner applies it. An unchanged schedule keeps its pending occurrence (#5744). `NativeSchedules`
  takes the definition id for its keys.
- **Instance reads by definition.** The workflow actor's `definition` label holds the definition id, which Studio's
  instance lists filter on, and the artifact id moves into the workflow header's type data, where the actor finds the
  workflow to run. The header holds six labels: definition, executable, the answered migration plan, and a model's
  three. A migration plan selects its instances by the `definition` label and then by the artifact in their type data,
  and a migration's `Rebind` changes the artifact in the type data, not the label.

## Mapping rules

**Activity types** resolve through the host's installed registry using the compiled key and pinned version.
A compiled intrinsic node carries `elsa.intrinsic.{kind}`. The mapper reads its `IntrinsicKind`
(Set, SetOutput, SetCorrelationId, SetInstanceName, Finish) and variable target directly.
A Finish names its outcome or computes it (spec 1248 FR-006, #6798): a literal must be a non-blank name, checked by
the mapper; an expression's value is read where the Finish runs, and a value that is not one outcome name (a
non-empty name, a list of one such name, or null for Done) faults the Finish with `finish.outcome.invalid`.
Merge, Reduce, Return and Control intrinsics are refused. A reusable activity's body may hold Set on one of its own
variables, Correlate (SetCorrelationId), Set Name (SetInstanceName) and the Set Output of a declared output (spec
1244). The engine host tells publication it can run these: it registers the `intrinsic` consumer for schema `1` (Set,
Correlate, Set Name) and schema `2` (Set Output of a declared output). Correlate and Set Name in a body label the
instance that called the activity, and a run read shows the two labels as the run's correlation ID and instance name.
An unavailable registration is refused with the node named. A CLR node whose descriptor, pinned
contract and activation agree on a type alias that no built-in uses is
an installed .NET activity (owner, 2 December: developers write custom activities as .NET types). The mapper binds its
registration's factory to a leaf whose inputs pass by their contract keys and whose result projections read at their
contract paths. The engine executes that leaf through a scope of the shell's services. The scope admits its connections
and credentials, binds its inputs by key, and returns its transition. A completion on an undeclared outcome, without a required result, or an
exception faults the activity. Publishing refuses, with the node named, an installed activity the shell does not
register and one that waits; the shell's toolbox lists such a type as unavailable, with the refusal as its reason. A
class on this old activity contract that takes child activities (a structure input) is refused too, since that contract
has no callbacks for its children: the refusal says to derive it from `Elsa.Activities.CompositeActivity` and register it
with `AddActivity` (below). A connection input is not refused (#6396):
its value is a connection reference with no secret, and the activity resolves the connection itself from its scope's
services (`IHttpConnectionApplicator`, which `HttpConnections` composes). The host applies its tenant's
connections only to a run the foundation admitted under that tenant, as it does for a protected HTTP job: the hosted call
carries the instance's tenant. A direct Test Run counts as the shell's tenant (spec 1261): its actors live in the shell's
private Test Run namespace, which keeps ingress and expiry apart but holds no connections, so its connections are the
shell tenant's, for installed activities and Send HTTP Request alike. In a run of another tenant the host closes the run scope's
`WorkflowConnectionAdmission`, so `HttpConnectionApplicator` refuses every connection however the activity built the
reference, and an activity whose connection input is bound faults before it runs. Both refusals carry one code,
`ConnectionNotAdmitted` (spec 1260), and one message that says the refusal is about the run and not the connection,
that the host applies its connections only to runs of its own tenant, and what the author can do. It is never
`ConnectionUnavailable`, which means a missing or broken connection. A connector throws its applicator's refusal; the host records that code and message on
the step, not a generic `exception` fault.
A credential input runs (spec 1263). It accepts only a secret reference (the credential-literal rule at publication),
and the mapper keeps that reference on the hosted node (`HostedActivityRef.Secrets`), never in its inputs, so no value
is in the published workflow, the run's state, its retry material or a background job's arguments. Each time the
activity runs, the host resolves the reference through the shell's `IRuntimeSecretResolver`, under the tenant whose
connections the run gets (the shell's tenant, for a run of that tenant or its Test Run namespace), registers the value
with the scope's `IRuntimeSecretMask` and sets it on the input. A rotated secret is read by the next activation. A step
faults before the activity runs with `hosted.secret-unavailable` (the shell composes no secret store or mask),
`hosted.secret-not-admitted` (a run of another tenant) or `hosted.secret-unresolved` (the store's failure code, never its
text). A secret bound to any other input stays refused.
To write a custom background activity (spec 1263), implement an `Elsa.Activities` leaf, mark the class with
`[Background]`, and register it with `services.AddActivity<T>()`.
For registered catalog nodes, the installed declaration determines background placement. If the compiled node
requests background placement and the declaration is missing, activation refuses the node before creating an
activation reference.

At startup the shell maps the published artifact against its installed activity registry before serving the slot.
A registration refusal, including a missing background declaration, is logged and leaves that slot unserved.
Reconstructing an already admitted run also maps its stored executable against the installed registry and checks
background placement. It does not re-admit the publication. Input evaluation and invocation-scoped connection
and secret checks still happen when the step is scheduled or invoked.

The worker runs after the requesting turn commits, in the job's tenant. `TimeoutInput` accepts the registered
input key or the property name that declares it. At scheduling, a positive timeout no longer than one day
(milliseconds or a duration) overrides `DefaultTimeoutMilliseconds`. An omitted, null or invalid value uses the
positive default, if one is declared. Without a usable input or a positive default, the activity has no time limit.
The limit counts from the moment a host starts the activity, so waiting in the queue costs nothing. On expiry the
activity completes on `TimeoutOutcome` if declared, or faults if none is declared, also when its code ignores its
cancellation. It faults too when the boolean input that `TimeoutFaultInput` names is on.
A worker can also validate its own inputs. Send HTTP Request refuses an invalid timeout before sending.

Connection admission, secret resolution and recorded-fault masking follow the same tenant-scoped rules as an inline
invocation. The activity remains responsible for any revealed value it writes to a result, warning or log.

**Installed composites** (spec 1265, ADR 0101 slice 4, #6396). A node whose registration in the activity registry is
a composite on the public contract (a class derived from `Elsa.Activities.CompositeActivity`, registered with
`services.AddActivity<T>()`) maps to the engine's one internal installed-composite node, `Native.HostedComposite`. Its
children keep their slots, in the order publication placed them, and its compiled structure payload rides on the node
(and in its recovery material). The engine calls `NativeExecutionOptions.HostedComposites` for each callback, inside
the turn; the in-process host's `InstalledComposites` resolves the pinned registration, creates the class in a service
scope of its own (a fresh object per callback), sets its inputs from their bindings as they
evaluate now, and calls `Execute`, `OnChildCompleted`, `OnChildFaulted` or `IterationOf` with the public
`CompositeContext`: its children by slot, its compiled structure, one input on demand, committed state (stored as
`{ "version", "state" }` and migrated through `MigrateState` when the class's `StateVersion` differs), scheduling a
child with a tag and variables, its running activations, cancelling one, completing and faulting. A callback that
throws while the composite runs, schedules a node that is not its own child, cancels an activation it does not run, completes on an outcome the
registration does not declare, calls `Record` (not kept for installed composites yet), or leaves the composite with no
child running or scheduled faults the composite (`exception`, `hosted.composite-child-unknown`,
`hosted.composite-activation-unknown`, `hosted.outcome-undeclared`, `hosted.composite-record-unsupported`,
`hosted.composite-stalled`); a composite that faults takes its running and scheduled children with it. A child fault
reaches `OnChildFaulted` under Fault (the run still ends on the first incident, as for any composite) and
`OnChildCompleted` with outcome `Faulted` under ContinueWithIncidents. Mapping refuses a child in a slot the
registration does not declare, a compiled structure of another kind or schema version, a credential or connection
input and background placement. A trigger under an installed composite is no place a run begins (`StartChildren` is
the rest of slice 4), and a live instance is not moved to another version across one.

**Structures.** Each structure payload maps onto the Native shape:
- Sequence's child order;
- If's Then and Else;
- Switch's cases, whose `conditionInputKey` bindings become `SwitchCase` conditions, and its mode: `MatchFirst` runs the
  first matching case; `MatchAny` (specs 1208 FR-031 and 1233, #6726) evaluates every condition first, runs every
  matching case's branch at once, and completes after the last of them with every matching label. Any other mode is
  refused;
- the loops' bodies;
- Parallel's branches;
- Flowchart's connections, start node and policy kinds as gateways. Two selected outcomes whose connections lead to
  one node run it once, after both arrivals (spec 1208 Q4, #6726);
- a GraphActivity descriptor becomes a `GraphBoundary`.

**Variables.** A `RuntimeVariableReference` carries a reference key and a declaring scope; Native names variables. The
mapper maps keys to names through the declarations. Workflow variables, with their initial bindings, become the
workflow's variables. The own variables of a composite whose structure supports scoped variables, such as a Sequence
or a Flowchart, become that node's variables, named by the node and the reference key. So one may share its name with a
workflow variable; a read resolves by its declaring scope. Publication refuses a container
variable whose protection policy this host cannot keep.

Native keeps the run's input under `input`, the workflow's outputs under `output`, and a loop's iteration values
under `currentItem`, `currentIndex` and `index`. A workflow variable may have any of these names (#6797): the mapper
keeps it under the name with an `@` in front (`@index`), and a name that starts with `@` gets one more, so no two
variables share a Native name. Every bound read, Set, capture and script read of the variable maps to that name, by
the key and declaring scope publication bound, so a read of the loop's `index` and a read of the workflow's variable
`index` inside the same For each reach their own. A fault or a warning that names the variable shows the name its
author gave it. A reusable activity's own variable keeps its name; a read, Set or capture of one named as a loop's
iteration value, inside that loop, is refused at publication.

**Incident strategy (spec 140, #6727).** The mapped workflow carries the strategy publication pinned. Under `Fault/1`,
as the designer's runtime runs it, a faulted activity raises a blocking incident and stays faulted, without cancelling
its children; its parent is told and may fault in turn with its own incident (a Parallel whose threshold can no longer
be met does); the run ends faulted, with the first incident's fault, once no scheduled work is left, or when its root
completes. Under `ContinueWithIncidents/1` (ADR 0101 decision 3) the faulted activity raises an open incident and ends
with no outcome, so no connection from it is followed; its composite is told through `OnChildCompleted` with outcome
`Faulted`; sibling branches carry on, a Sequence goes on with its next step, a loop with a fault anywhere in its body
starts no further pass and ends with no outcome in turn, a ParallelForEach gives the remaining items their pass first and
then ends the same way, a Parallel counts the branch as faulted
rather than toward its threshold, a reusable workflow whose body faults selects no outcome, and the run ends Finished
with its incidents. Under `WaitForRetry/1` the faulted activity is
held with the inputs it had until an operator retries it, as [Runtime faults](../runtime-fault-behavior.md) explains, and
a fault that can't be held ends the run as under `Fault/1`. The journal records the incident with its code and
message, and a run read shows it on the activity. Any other strategy, a custom one or another version, is refused at
publication on the root: "Incident strategy '{alias}' version {version} does not run on this host, which runs Fault,
ContinueWithIncidents and WaitForRetry (version 1). Choose one of them." Strategy resolution batches (FR-023 to FR-027), custom
strategies and actions, and incident resolution are not run on an engine host.

**Step warnings (#6795).** A step records a warning on its execution through `ActivityContext.Warn`, a host expression
through `HostExpression.Warn`, an installed activity through `NativeHostedCall.Warn`. The journal keeps it with its
code, message, severity and details, never a value; one raised while the step's inputs are evaluated is read with the
step when it starts. A run read returns them as the activity's `warnings`: source `input` when they name an input,
`step` otherwise. Recorded so far: `VF-READ-001` (spec 1222 FR-011), `json-unmatched-member` from an installed
activity's input (spec 1207), `VF-NULL-001` for each DefaultOnNull substitution, and
`variable.lost-update` (spec 1221 FR-011). A script step and an input expression also record what their evaluator
reports, such as `VF-UNDEF-002`, `VF-UNDEF-003` and `VF-NUM-001` ([definition values](../reference/workflow-definition-values.md)), and `VF-LIB-001` with the namespace and
hash of a JavaScript library they used (spec 1252 FR-015). An input expression names roots only, such as `args`, never a
member below one. A step whose inputs are refused faults before it starts, and the run read shows no start for it.

**Testing one installed activity (spec 221).** A published .NET activity can run on its own, as the root of a Test Run.
It must be a leaf that is declared `ReplaySafe`, and the host must run exactly the selected version. A workflow may move
to a newer compatible version; a test never does. The start request is refused with `activity-test.refused` and the
reason, which Studio shows. An accepted run that no longer finds its version faults with the same code. The result holds
the declared outputs the activity produced: one produced as null stays null, one not produced is left out.

**Picked members (#6949).** A binding that reads one member of a result, a variable or a workflow input keeps its source
and the picked names apart (`MemberRead`). A member the value lacks fails the step before it starts with `VF-SEL-001`,
unless the input is optional and accepts null, which the node's pinned contract says, or the activity's registration
where the node pins none. A name looked up in a list, text, number or Boolean fails every input, with `VF-SEL-003`. A
Set, Set Output or other intrinsic always needs the member. The message names the members and the source, never a value.
A null source or a null on the way reads as null (spec 1215, binding contract section 4). A leaf that waited resumes
with the inputs it started with. A composite's bound input properties are set at each callback (ADR 0101 rule 2), so a
missing member fails it there as at its start; an installed composite that reads an input through its context, as If and
ForEach do when they start, meets it only where it reads.

**Variable writes (#6796).** Each written variable has a version per location, kept in the instance state: `w:/` for a
workflow variable, `f:{frame}/` or `s:{scope}/` for a frame's or a lexical scope's, followed by its name. A step's read
set holds the version of each variable it read; it is kept while the step waits, and a retry keeps it. Set and output
captures apply spec 1221's commit rule: a blind write or one on a current base applies; one on a stale base applies,
the last write wins, and the writer records `variable.lost-update`. A node pinned to `Fault` keeps the values it read
instead, and faults with `variable.lost-update` when the current value differs, before any of its writes applies. A
turn runs one step at a time from its inputs to its commit, so only a step that waits between them can write on a
stale base. The engine keeps no write history and does not keep the overwritten value; [ADR 0092](../adr/0092-variable-reads-and-writes-share-one-versioned-lifecycle.md)
says what is not in 4.0.

**Inputs** become Native bindings:

| Compiled source | Native binding |
|---|---|
| Literal (also Object, Default, Connection) | `LiteralBinding` |
| VariableRead, VariableMember | `VariableBinding`, with the member path |
| WorkflowRequest, WorkflowRequestMember | a read of the run's `input`, with the member key and path |
| ActivityResult, ActivityResultMember | `ResultBinding`, with the Native path of the projection (below) |
| Expression (JavaScript, Liquid) | the host expression binding (decision 2) |
| SecretRead | refused: secrets are outside release 1, except on a credential input of an installed activity (spec 1263), where the host resolves it when the activity runs |

- **Paths.** `VariableBinding` gains a path, as `ResultBinding` has. A Native path splits on `.`, so a member segment
  that holds a dot, or is empty, is refused. The host advertises this as the runtime capability link
  `member-paths-split-on-dot`, and Studio's data chooser refuses such a member name while authoring, with the same
  guidance: read the whole value and select the member in an expression (#6692).
- **Result projections.** For an installed activity, a compiled read uses the projection path pinned by the
  activity contract or declared by its registration. A graph boundary exposes its own outputs by reference key.
  Native keeps one result per node in each loop pass that has iteration variables, and one per node for the rest of the
  run. An iteration-scoped read (`ProducerScopeId`) reads the result of its own pass, also where passes overlap,
  and reads null for a step that has not run yet in that pass. One exception: a bulk dispatch runs an item's Dispatch node
  and its completion branch as two children of the loop, so an optional read of the Dispatch result in that branch reads the latest item's.
- **Conversions.** The engine applies the conversion plan publication pins (spec 1228), with the values the designer's
  runtime gave, at three places: where an input binding is read, where an expression parameter is read, and where a
  capture is written (#6694). The mapper turns a plan into a `Conversion` of the Native model, which does not know the
  designer's plan types: a binding becomes a `ConvertedBinding` around its source, a capture an entry of
  `Node.CaptureConversions`. A literal is converted where it is mapped. Null converts to null.
  - Identity and nullable compatibility change no value and map to the plain binding.
  - `NumericWidening`: a number stays the number it is; any other value does not convert. An expression's result
    must also be a number the source type holds (2^40 under an Int32 to Int64 plan does not convert), as on the
    designer's runtime, which reads the result as the source type.
  - `NumericToString`: a Double as its round-trip text (`10.50` gives `"10.5"`).
  - `RecursiveCollection`: an array, each element kept; under a numeric element plan every element must be a number.
  - `CanonicalAny`: the value as canonical JSON, object members in ordinal order at every depth. Text stays text.
  - `elsa.json@1` into Any, JsonObject, JsonArray, Boolean, String or a number: formatted content is parsed as JSON, and a
    JSON value is checked against the target, also when its source declares a fitting shape ("a JSON array is not a JSON
    object"). Null is no mismatch: the input's own null rule decides. Publication already refuses an `Auto` binding whose
    two declarations can never match (`JsonShapeMismatch`, spec 1228 FR-021a). A scalar target takes a JSON value of its own kind only; text is never
    parsed into a boolean or a number (FR-025). A Send HTTP Request `ResponseBody` captured into an Object variable
    plans this conversion.
  - `elsa.json-string@1`: the value as the text of its JSON.
  - The limits of a plan that changes a value (depth, items, payload bytes) are carried and checked as the designer's
    runtime checked them: a collection conversion counts the items of its own array and does not walk into them. A plan that
    changes none is not checked where the value is read: its limits, and for an identity plan its types, are
    publication's to hold.
  - A value in which an object names one member twice does not convert into a JSON value ("an object names member
    'a' twice, which a value on this host does not hold"): a value on this host holds one member of a name. The
    designer's runtime kept both members; neither spec 1228 nor ADR 0091 speaks of repeated names. `elsa.json-string@1`,
    whose result is text, keeps both.
  - An expression with a pinned plan is evaluated as the plan's source type, whatever the plan, then converted, as
    on the designer's runtime. Under an Int32 to Int32? plan a Liquid template that renders no number faults the node.
  - A value that does not convert faults its node and writes nothing: `input.conversion.failed` for an input or a
    parameter ("Node 'check', input 'Condition': The value does not convert: ..."), `capture.conversion.failed` for a
    capture ("The value captured into variable 'reply' does not convert: ...").
  - Refused at publication, naming the conversion, its types and the input or capture: `elsa.xml@1` and any profile
    this host does not know, `elsa.json@1` into a registered type or a collection, a pinned depth above 256, a transient resource or a durable
    reference under any plan that changes a value, and a plan whose parts do not fit together. The message reads
    "This host applies no elsa.xml@1 conversion from String to Any: this host does not know the conversion. Remove the
    conversion, or read a value of the input's type."
- **Send HTTP Request.** The mapper sets `DesignerResult` on every published node, so the Native activity returns what
  the designer's activity returns (spec 1250): `ResponseBody` is the body as text, empty for an empty body and never
  parsed, and `ResponseHeaders` holds each header's values as an array under the name the server sent. A response that
  names a charset the host does not know faults the activity with `http.response.invalid`. Headers that carry
  credentials back (`Set-Cookie` and the like) are still left out, as for any Native request. Its whole result is the
  designer's `{ statusCode, responseBody, responseHeaders }`, each member null without a response (spec 1257).
- **Designer results.** Write HTTP Response, Cron, Timer, Run JavaScript and HTTP Endpoint take `DesignerResult` too
  (spec 1257): each completes with the designer's result shape, so their outputs and whole result read as Studio
  describes them. HTTP Endpoint adds the designer's request as `Request` beside the Native request's members. The HTTP
  edge stamps the request with the path below its base path and the text of a JSON body, which the designer's request
  holds; the path reads in lower case, as the designer normalizes it. Header names stay lower case, credentials stay out
  and repeated fields stay joined, each as one value in an array. The HTTP Endpoint's whole result is not mapped.
- **Captures and input.** Output captures become `Node.Captures`, and the input contract becomes the run's input.
- **Dispatch.** A Dispatch Workflow names a definition, and the Native child start takes a workflow id. The mapper keeps
  the definition id as given, and the exact child that publication pinned for a fixed id. The child starts on that pin.
  Without one, the Native model asks the host's `NativeExecutionOptions.ServedWorkflow` for the artifact that serves the
  definition when the child starts. A refusal from the host faults the step.
  - The child starts with the Dispatch Workflow's correlation id, or with its parent's when none is set.
  - A waited child is the parent's own (attached). The foundation ends it with a cancelled parent, a cancelled
    Dispatch Workflow cancels it, and the parent is told of every end of the child, an operator's cancel included.
    No input turns this off: Dispatch Workflow has no Cancel child on parent cancellation (spec 1245 FR-028).
    A step that cancels the run in the turn that starts a waited child withdraws that start: the child never runs and has
    no record.
  - A child that is not waited for is detached, and nothing cancels it with its parent.

## Expressions (decision 2)

- **The model.** A new `HostExpressionBinding` in the Native model carries the language, the text, the result type,
  the options and the parameters. Each parameter is a Literal, Variable, ActivityResult, WorkflowRequest or
  WorkflowInstance read. The model resolves the first four from the frame's scope as for any other binding, and the
  last from the instance: its id, and its correlation id, which the model keeps in its state beside the label.
- **Variables an expression reads (spec 1222).** Publication pins a variable the source names (`variables.X`,
  `getVariable('X')`) as a parameter keyed `variables.<name>`, so it reaches the host as any other parameter does. The
  host declares it on the `variables` surface, which is where the script reads it. An expression with a computed or
  opaque read (`variables[key]`, `variables` used as a value) carries publication's fallback marker. For it the mapper
  puts `VariableReads` on the binding: each candidate with the Native variable that serves it. The model passes the
  frame's visible variables by name with each evaluation, and the host reads them only through that list.
  - A name that is no candidate reads `undefined` (nil in Liquid), and the host reports `VF-READ-001`. It is recorded on
    the execution of the step that evaluated the expression, and the host's log keeps a line too (#6795).
  - A candidate this host does not map keeps the mapper's refusal. Mapping still succeeds. The node faults only when a
    script reads that variable, also when the script catches the error. No publication reaches this today: a
    container's own variables are mapped, and a compiled variable cannot be transient. The rule is there for when a candidate is one this host does not map.
  - A marker without candidates is what placement gives a script in a reusable activity's body, whose reads
    publication does not resolve. Every read it makes, named or computed, is served from the variables visible to the
    node. The mapper lists them: the variables of the loops and containers around the node inside the body, then the body's
    own variables (the workflow's, for such a marker outside a body). A ForEach whose `ExposeIndex` is the literal
    `false` contributes no `currentIndex`.
  - An expression without the marker gets no lookup, so it cannot read a variable it does not name.
- **A body's variable named as a loop's own.** A bound read or a Set of a reusable activity's body variable named
  `currentItem` inside a ForEach in that body, `currentIndex` inside one that exposes its index, or `index` inside a
  For, is refused: Native resolves a name innermost first and would use the loop's value. A ForEach whose `ExposeIndex`
  is the literal `false` declares no `currentIndex` in Native either (spec 1256), so it hides nothing of that name. A
  workflow variable of such a name is kept apart (see "Variables"), so it is never refused for its name. Under a
  marker without candidates the loop's own is listed and the body's is not, which is how publication resolves the name;
  under a ForEach whose `ExposeIndex` is the literal `false` no `currentIndex` of the loop is listed, so the body's
  `currentIndex` is.
- **The host.** It supplies `INativeExpressions` on `NativeExecutionOptions`, a synchronous evaluator, because bindings
  are evaluated synchronously inside a turn. The Workbench adapter calls the default shell's
  `IPortableExpressionEvaluator` under `binding-readonly-v1`. The available languages come from the shell's
  `IPortableExpressionHandler` registrations. The adapter opens one service scope per turn that evaluates an
  expression. An evaluation that does not complete synchronously faults the run.
- **Reusable activity bindings ([#6710](https://github.com/elsa-workflows/elsa-foundation/issues/6710)).** Defaults and
  output mappings use the same host expression binding. A default reads earlier resolved inputs when its member is
  omitted. An output reads the reusable activity's own inputs and variables when it completes. Admission names the
  member if the shell has no registered handler for its language. Evaluation checks the JSON result against that
  member's declared type.
- **Undefined results.** The mapped workflow carries the executable's `UndefinedAsNull` policy. The model
  passes it with each host expression and each RunJavaScript program, and the host sets it on the evaluation request.
  Without the policy an undefined JavaScript binding result fails with `VF-UNDEF-001` and an undefined member of a
  value is dropped. With it both read as null. A migration between two versions whose policies differ is refused
  (`ValuePolicy`): a live node keeps its bindings across a migration, and the policy would change what those
  unchanged JavaScript bindings yield. The refusal is wider than it must be, since a workflow whose live nodes hold no
  JavaScript could move safely.
- **Failure.** Without an evaluator, or when the evaluation throws, the activation faults with `expression.failed`,
  naming the node and input.
- **A script body's workflow state (spec 1264, #6792).** A RunJavaScript node whose publication pinned a body read plan,
  a may-write set or mark, or workflow-state access gets `Node.Script`: its pinned names, its computed-read candidates,
  then every variable visible where it runs, each with the Native variable that serves it or the mapper's refusal; the
  loops' items and indexes as read-only names; and whether it may use `workflowState`. The model gives the step an
  `INativeStepState` over it. Reads go through the model's own read, so they are recorded for the lost-update rule.
  Every write (a variable, an output, the correlation id, the instance name) is kept on the step state and applied in
  the step's `Complete`: checked first (Set Output's rules, the label size, each variable's null contract, the node's
  lost-update mode), then applied, the script's variable writes before the captures. A step that faults or is
  cancelled applies none. A script in a reusable activity's body has no `workflowState` (VF-STATE-002). The host adapts the step state to the JavaScript evaluator's variable session and
  workflow-state surface. This is an interim piece of ADR 0101 slice 3 (#6779), which owns where the surface goes when
  RunJavaScript becomes its module class.

## Where it lives

The mapper, the coordinator and the engine trigger extractor read `Elsa.Workflows.Runtime.Core` models, the executable and the
activation commands, which layer 3 does not reference. So they live in a host-side project,
`Elsa.Workflows.Engine.Serving`, which references those contracts, the Native model and WorkflowActor.
The original Workbench Core Preview shared the engine registry between the root host and the default shell.
Current Workbench uses the shell-owned Actor runtime and serving registry. See the
[workflow execution architecture](../how-a-workflow-executes.md).

## Slices

1. This design note.
2. The expression seam in the Native model, with `VariableBinding` paths and visible variables, and checks on a
   stand-in evaluator.
3. The host evaluator in the Workbench, over `IPortableExpressionEvaluator`.
4. The workflow actor's definition label and artifact pinning, with migration plans selecting by both, and
   `NativeSchedules` keyed by definition.
5. `NativeExecutableMapper`, with checks from compiled executables of the GA test drive's workflows.
6. The engine coordinator and the engine trigger extractor, with activate, deactivate, refusal, discard, revert and
   ensure-serving checks.
7. Core Preview composition: the shared registry, the serving set's routes, the schedule actor hosted beside the
   workflow actor, and the toolbox's `engine-unsupported` set.
8. The K10 journey: design an HTTP workflow in Studio, publish it, call its route, and see one completed instance.

## Outside this path

- Secrets in bindings (refused, as above, except on an installed activity's credential input), and the conversions listed as refused under "Conversions". A connection
  reference binds as a literal (#6396).
- The null contract of an enum-typed or other registered value-type workflow variable, of a reusable activity's own
  variables and of a Set Output's value (#6794): the mapper reads no type registry, so these accept `null`.
  Activity inputs, Sets and captures into `Boolean`, number, date, time, `TimeSpan` and `Guid` variables apply
  `VF-ACT-004` and `DefaultOnNull` (see [definition values](../reference/workflow-definition-values.md)).
- A `VF-UNDEF-001` fault for a consumed RunJavaScript result that is undefined: the engine's RunJavaScript
  returns null for a program whose own value is undefined, under either policy, as the script evaluator it shares with
  the designer's runtime gives it. Publication refuses a bound result whose script has no return statement
  (`VF-UNDEF-001`).
- The record of a computed variable read (spec 1222 FR-010): the engine keeps no input read set, so a read is not
  recorded with its version. The engine also holds no withheld value, so the protection checks of FR-018 and FR-020
  have nothing to refuse here.
- Studio's run views on the projections, which is the rest of K10.
- Several engine nodes: each rebuilds its registry from the publication journal on start. Telling the other nodes of
  a new activation is a follow-up for the cluster profile.
