---
status: proposed
date: 2026-12-09
---

# Unobtrusive activities on the kernel: one class per activity, one registration contract, module-owned waits

Status: proposed (9 December 2026). The direction is the owner's decision of 9 December 2026
([#6760](https://github.com/elsa-workflows/elsa-foundation/issues/6760)): the kernel stops knowing specific
activities before 4.0 GA, and no compatibility is kept. This ADR designs how. The owner answered its five design
questions on 9 December 2026 ([Decided by the owner](#decided-by-the-owner)). The slices in
[Slice plan](#slice-plan) are filed once the ADR is accepted.

## Context

The engine of the Native model is callback-driven today. A `CompositeActivity`
(`essentials/src/Workflows/Runtime/Native/Model/Authoring.cs`) has `Execute(CompositeContext)`, `OnChildCompleted`,
`OnChildFaulted` and `IterationOf`. A leaf implements `ILeaf.ExecuteAsync` and returns a `Transition`. A stateful
activity suspends with state and triggers and resumes on a fresh object. The engine follows what the callbacks ask.

Three things around that engine name specific activities.

**Native twins.** Every built-in activity exists twice. Studio authors against the designer class in its module
(for example `Elsa.Activities.Switch.Activities.Switch` in `essentials/src/Activities/ControlFlow`), which carries
the descriptor attributes (`[ActivityInput]`, `[ActivityOutcome]`, `[ActivityChildSlot]`, `[ActivityStructure]`,
`[Version]`). The kernel runs a second class (`Kernel.Native.Switch` in `Native/Model/Activities.cs`). Since the old
core was retired (#6227), the structural methods of the designer classes have no caller; those classes are
descriptor sources only. Three files join the two halves:

- `Native/Model/ActivityCatalog.cs` (`NativeActivityCatalog`): `Runs` maps 28 designer CLR type names to Native
  classes, `Declared` maps 8 declared type keys onto those CLR names, and `Unsupported` is a deny-list of 10 types
  that belong to other modules (BPMN, Compensation, ReadLine, HumanReview, RunEtl, RunRules).
- `KernelHost/NativeExecutableMapper.cs` (1,052 lines) translates each activity's shape: Sequence order, If
  branches, Switch cases, loop bodies, Parallel branches, Flowchart connections and gateways, GraphActivity
  boundaries, Decision and user-task bindings, Dispatch test-run children.
- `KernelHost/NativeActivityShapes.cs` holds per-activity input rules and result projections, and refuses every
  read whose shape differs between the two classes.

**Closed registration.** A host or module can install only a leaf that runs once and finishes. The mapper sends
an unknown type key to `Native.HostedActivity` (`Native/Activities/Authoring.cs`), and
`KernelHost/InstalledActivities.cs` runs the registered `IActivity`. An activity that waits, takes children, or has
a credential or connection input is refused (`InstalledActivityGap`, `RequireHostedShape`) and hidden from the
toolbox (`KernelInProcessHosting/KernelToolbox.cs`). Only the kernel's own package can provide a composite or a
waiting activity.

**Kernel-built trigger kinds.** The Native model has a closed set of triggers and effects (`EventTrigger`,
`TimerTrigger`, `ChildTrigger`, `HttpTrigger`, `UserTaskWaitTrigger`; `PublishEffect`, `DispatchEffect`,
`EmitEffect`, `ExitEffect`, `HttpSendEffect`, `EmailSendEffect`) and one `switch` over each in
`Native/Model/NativeModel.cs`. It models the kinds concretely: `HttpRoutes.cs`, `HttpRouteTemplate.cs`,
`HttpRouteMatcher.cs`, `HttpFields.cs`, `Schedules.cs`, `UserTaskWaits.cs`, `TestRunWaits.cs` and
`StartTriggers.cs`. The rule for where a run can begin walks `Sequence` and `Flowchart` by type
(`HttpRoutes.StartsOf`, `NativeSchedules.StartPath`). The activity context carries services of specific activities
(`ActivityContext.Http`, `.Scripts`, `.Decisions`). The host reads two marker attributes by type to decide whether a
first burst may run before the run is recorded (`[EffectFree]`, `[TimerWait]`,
`KernelInProcessHosting/KernelPublishedRunDispatcher.cs`).

The cost shows in the held gap issues #6721–#6729. Seven of the nine are a difference between a designer class and
its twin: a result the twin shapes differently (#6722, #6725, #6729), an input the twin does not model (#6723,
#6724, #6728), or a mode the twin does not read (#6726). #6721 is a module composite that has no twin, so it cannot
run at all. #6727 is engine behaviour.

Two terms used below. The **engine** is the Native execution model that runs a workflow's activities inside a
run's turn. The **kernel** is the engine with the host around it that publishes, serves and starts workflows
(`Native/Model`, `KernelHost`, `KernelHosting`, `KernelInProcessHosting`, `WorkflowActor`).

## Decision

### 1. One class per activity

Each activity is one class in its module's package. The class the engine runs is the class the designer describes.

- **The surviving class is the module's.** It keeps its place (`Elsa.Activities.ControlFlow`,
  `Elsa.Activities.Http`, …), its descriptor attributes and its construction through the host's services. It takes
  over the behaviour of its Native twin: the twin's callbacks, state records and iteration rule move into it.
- **Deleted:** every class in `Native/Model/Activities.cs` and `Native/Activities/*.cs` that runs a designer
  activity, `NativeActivityCatalog`, `NativeActivityShapes`, the per-activity rules in `NativeExecutableMapper`,
  `Native.HostedActivity`, `INativeHostedActivities` and `InstalledActivities`.
- **What stays in the engine is engine vocabulary.** Variables, outputs, the correlation id, the instance name and
  Finish (the five intrinsics, `Native/Model/Intrinsics.cs`), bindings, scopes, frames, history and recovery. The
  boundary of a placed reusable activity (`GraphActivity`: its declared inputs, variables, outputs, outcome
  mappings and closed scope) is also the engine's own construct, like a call to a function, and is no registered
  activity. `Complete`, which ends such a body, is a registered leaf.

**Descriptors.** One describer reads a class and produces its `ActivityDescriptor` (section 5). It reads the
attributes the class already carries and the base class it derives from. Nothing else writes a descriptor for a
class: Studio's toolbox, publication and the engine all read that one record. An activity defined as data (a
placed reusable activity, an agent a provider publishes, ADR 0094) supplies its descriptor through an activity
source (section 2).

One class means one shape. An input has the type the class declares, and a result has the members the class
returns, written with the activity value JSON profile (`ActivityValueJsonProfile`). The conversion and refusal
rules of `NativeActivityShapes` have nothing left to convert.

**Attributes are optional.** *Amended 2026-12-29 (owner decision): a class without a type key was refused, and only marked
properties were inputs and outputs.* An activity class needs no attributes. They add metadata or fix a name.

- **Inputs** are the public properties with a public setter. `required` or `[Required]` makes one mandatory. An input that the
  author leaves out holds no value, so the property keeps what the class gives it, such as `= 10`.
- **Outputs** are the public properties of the result. A result that is one value, such as text, a number, a list or a type
  with its own JSON converter, has none. An output by convention is optional, because an activity can complete without a
  result; `[Output]` promises that it is always there.
- `[ActivityIgnore]` keeps a property out of both. An input whose type is a callback, or an interface that is no list and has no
  JSON converter, is refused when the class is registered: it is a service, not a value.
- The describer, the engine and the generator of the C# workflow methods apply the same rules. In the project it
  generates for, the generator warns about a text input that is named like a secret and isn't marked as one.

**Type keys.** An activity can declare its type key: `[Activity("Elsa.Switch")]`. A class without one gets the first part of its
assembly's name and its class name: `Acme.SendInvoice` for `SendInvoice` in `Acme.Billing.dll`. Every built-in activity declares
its key. Two classes with the same key are versions of one activity only when both declare it; otherwise they are refused.

- A key is `{Owner}.{Name}` in Pascal case, compared ordinally: `Elsa.HttpEndpoint`, `Acme.SendInvoice`. A group can stand
  between them, for activities that belong together: `Acme.Orders.CreateInvoice` (*amended 2026-12-29, owner decision*). The
  owner prefix `Elsa.` is reserved for packages of this organization.
- A key never contains a CLR namespace. A declared key does not change when the class moves or is renamed, so a class that is
  renamed after workflows use it declares its old key. The same holds for the key of an input or an output.
- The built-ins take `Elsa.Sequence`, `Elsa.Flowchart`, `Elsa.If`, `Elsa.Switch`, `Elsa.For`, `Elsa.ForEach`, `Elsa.ParallelForEach`,
  `Elsa.While`, `Elsa.Do`, `Elsa.Parallel`, `Elsa.Break`, `Elsa.Complete`, `Elsa.WriteLine`, `Elsa.WriteLines`,
  `Elsa.Fault`, `Elsa.Inline`, `Elsa.RunJavaScript`, `Elsa.EvaluateDecision`, `Elsa.CreateUserTask`, `Elsa.Event`,
  `Elsa.PublishEvent`, `Elsa.Delay`, `Elsa.DispatchWorkflow`, `Elsa.HttpEndpoint`, `Elsa.WriteHttpResponse`,
  `Elsa.SendHttpRequest`, `Elsa.Timer` and `Elsa.Cron`. Eight of these are declared today; the others replace a CLR
  name.
- The CLR-name fallback (`TypeAliasConvention.CanonicalAlias`) is removed for activities, and so is
  `[ReplacesActivityType]`. No alias table from old CLR names is kept (owner decision: no compatibility). A stored
  definition that still names a CLR key is refused as an unknown activity; it is published again from its source.

**Versions.** An activity has a semantic version, `[Version("4.1.0")]`, as today. A published node pins its type
key and version, and the registry resolves that pin by one rule:

- The latest registered class with the same type key and the same major version runs the node. A minor or patch
  release may add an optional input, an output or an outcome and may change behaviour that the descriptor does not
  describe. It keeps every input, output, outcome and slot of the pinned version, and it reads the state earlier
  releases of that major wrote (section 4, rule 4).
- A new major version is a new contract. The module keeps the earlier major registered as a second class for as
  long as published definitions pin it. A node whose major is not registered is refused at publication, and a
  served workflow that holds one is reported with the node named.
- The class can be older than the pin, when it has everything that the workflow uses of the pinned version: every input
  that the node sets to something else than its default, every output that the workflow reads, the slots and the structure.
  What a script reads from a whole result, or a later step from a variable that holds one, can't be checked: an output that
  the older class lacks is then missing from the value.
  Otherwise the node is refused the same way, and the refusal names what is missing. *Amended 2026-12-28:* an older class
  was always refused. In a cluster that is upgraded host by host, that stopped every workflow published on an upgraded host
  from running on the others, and after a rollback on all of them.

*Added 2026-12-28.* During a rolling upgrade, and after a rollback, the class that runs a node is therefore the one of
the host that has the run at that moment, and a run can go from one host to another at every step. So for a minor or patch
release:

- **Behaviour.** Old and new behaviour must both be right for every published workflow of that major, also when one run
  meets both. That includes an added outcome, which an older class never takes. A behaviour that must not mix, or that a
  workflow must be able to choose, gets a new optional input, or a new major version.
- **Inputs.** An added input accepts null or declares a default, and with that value the activity does what it did before.
- **State.** A new `StateVersion` is written by one release only after an earlier release could read it: the engine also
  calls `MigrateState` for state of a later version. Without that, a run that goes back to an older host faults. The same
  holds for what else a running activity saves: a new kind of job (`Wait.ForJob`), its arguments and the payload of an event.
- **Kind.** The activity stays a leaf, a waiting activity or a composite, with or without `[Background]`, because a saved run
  waits in the way that belongs to its kind.
- **Use.** Workflows use added activities, inputs and outputs only after every host has the release. A run that needs one
  on an older host is set aside as faulted, until an operator recovers it
  ([clustering](../host-feeds/clustering.md)).

*Amended 2026-12-24 (#7181).* A workflow file pins the same way. Every `activityVersionId`, in files, the catalog and
the API, is `{type key}@{version}` without build metadata, for example `Elsa.WriteLine@4.0.0`; people write these files
by hand, so this form is fixed from 4.0 on. When a host loads a file, it replaces each pin by the installed version, which
must be the pinned one or later: unlike a published workflow, a file doesn't say what it uses of each activity. A reusable activity keeps the exact
version its author gave it. Studio makes its type key from the display name alone, so every host gives the same key, and
the key never changes after creation (#7203). A host that edits an activity in Studio takes no version of it from a file,
and a version that is already on a host with another contract is refused ([ADR 0107](0107-an-activity-version-fixes-its-contract-not-its-wording.md)). Source builds carry their line's version (`4.0.0-dev`), which sorts below every preview and
release of that line, so files they write load there too. An activity's own `[Version]` is part of this contract: its
major must not change between releases without keeping the earlier major registered and in the catalog. An id has at
most 128 characters.

### 2. One public registration contract

A module or host registers an activity with one call, in its feature's `ConfigureServices`:

```csharp
services.AddActivity<SendInvoice>();
```

Every registration ends in one **activity registry** (`IActivityRegistry`). The registry is the single resolver:

| Reader | Reads |
|---|---|
| Studio's toolbox and authoring catalog | Every registration's descriptor and availability, through one reconciliation source that replaces the CLR assembly scan for activities |
| Publication | The descriptor a node pins: inputs, outputs, outcomes, slots and structure schema are checked against it, and an unavailable or unknown activity is refused |
| The engine | The registration a node's pin resolves to, from which it creates the activity for each callback |

The contract covers every kind of activity from any package:

- a **leaf** (`IActivity`): runs once and ends in a transition;
- a **composite** (`CompositeActivity`): schedules children and decides on their callbacks;
- a **waiting activity** (`StatefulActivity<TResult, TState, TEvent>`): suspends with state and waits, and resumes.

Credential inputs, connection inputs and background placement are declarations on the class that the engine
honours for any registered class. The four `InstalledActivityGap` refusals are removed.

**What the kernel reads about an activity is on its descriptor.** The facts the kernel reads by type today become
declared traits, with the meaning they have today:

| Trait | Declared with | The kernel uses it to |
|---|---|---|
| Side effects: replay-safe or external | `[ActivitySideEffectProfile]` (exists; replaces `Kernel.Native.[External]`) | Commit an external attempt before it runs in Durable mode |
| Background placement | Registered `Elsa.Activities` leaf with `[Background(TimeoutInput, DefaultTimeoutMilliseconds, TimeoutOutcome, TimeoutFaultInput, MaxAttempts, FirstRetryDelayMilliseconds)]` | Run the leaf as background work after its requesting turn commits, complete on the timeout outcome if configured, and run it again after a retryable fault if it allows more than one attempt |

(Changed 2026-12-31: the traits `[EffectFree]` and `[WaitsOnTimerOnly]`, which allowed a first burst before the run was recorded, are
removed. Whether a run and its first burst are stored together now follows from the side effects and the background placement of its
activities, among other conditions: [Atomic first turn](../../modules/Workflows/src/Runtime/Hosting/README.md#atomic-first-turn).)

**Background timeouts.** The host and modules use `BoundedTimeout` from `Elsa.Primitives` for their shared JSON
interpretation and one-day bound. The host gives the model a reader, so the model references only its contracts. The
model saves the limit with the job. It counts from the moment a host starts the activity, because an author sets it for
the work and not for a busy cluster. A new attempt after a host failure gets the full limit again. A worker's module
controls each attempt's transport cancellation using the worker token and the same parsed input. An invalid timeout keeps
the declared fallback. Send HTTP Request refuses the invalid value before sending.

**Invocation variables and execution settings.** A leaf requests `IActivityVariables` with
`UsesInvocationVariables`. The engine supplies it only to an inline invocation with the existing published access plan.
A read returns a JSON copy, a missing name or a value-free refusal, uses the nearest authorized lexical binding and
records the actual read. The engine stages admitted writes, returns pending values to that invocation and commits
successful writes before explicit captures. Refusal, cancellation or fault discards staged writes. The service expires
when the invocation ends. `IActivityWorkflowState` remains a separate capability for outputs and labels. It is absent
from reusable bodies that only have local variables. `IActivityExecutionSettings` exposes the workflow's pinned
`UndefinedAsNull` policy read-only. `IExecutionWarningSink` records a warning on the step, in its protected form when
the step has a protected input or a secret. A read of a protected workflow variable does not select that
form. The Scripting module uses these services to run JavaScript and translate its typed result and outcome selection.
The kernel applies the same value and commit rules without selecting a JavaScript evaluator.

**Built-ins register the same way.** `ActivitiesControlFlowFeature` registers If, Switch, For, ForEach, ParallelForEach,
While, Do and Parallel; `ActivitiesSequenceFeature` registers Sequence; `ActivitiesFlowchartFeature` registers Flowchart,
which runs on the graph engine (`Elsa.Workflows.Runtime.Graph`) from its own package; the HTTP module registers
HttpEndpoint, WriteHttpResponse and SendHttpRequest; the Scheduling module registers Timer, Cron and Delay;
Primitives registers Event, PublishEvent, WriteLine, WriteLines, Fault, Inline and Break; Complete,
DispatchWorkflow, RunJavaScript, EvaluateDecision and CreateUserTask register from their modules. No package of the
kernel references an activity package, and an architecture test holds that.

**Activity sources.** A module whose activities are data, such as the operations of an imported API, registers an
`IActivitySource`, which returns their registrations. No activity needs a class of its own: the factory receives the
input values, and one implementation can serve all of them.

```csharp
public IEnumerable<ActivityRegistration> Activities() => operations.Select(operation =>
    new ActivityRegistration(operation.Describe(), (services, inputs) =>
        new CallOperation(services.GetRequiredService<HttpClient>(), operation, inputs)));
```

- The descriptor is all that readers know about such an activity. The toolbox, publication, the result shape in Studio
  and the engine read it as they read the descriptor of a class, and the feature of the source is the activity's feature.
- `ActivityInputs` follows the input rules of a class: the same conversion, treatment of null, warnings, secrets,
  connections and fault codes. A test runs each rule against both. A resumed activity gets the inputs of its first call.
- Inputs have the built-in types or `Any`. Another .NET type, a converter on a property and children need a class.
- A source reads what the host already has, never the network, and its activities stay the same while the host runs. Every
  service scope that resolves the registry reads it, so it keeps what it parsed. An activity whose contract changed needs a new version.

**Availability (absorbs #6757).** A registration can say that its activity does not run on this host, with a
reason an author can act on:

```csharp
services.AddActivity<RunEtl>(activity => activity.UnavailableWhen(services =>
    services.GetService<IEtlRunner>() is null
        ? "ETL runs need the ETL runtime, which this host does not compose."
        : null));
```

The registry answers the registration with its reason. The toolbox lists the activity as unavailable with that
reason (ADR 0026's policy stack takes it as one more layer), and publication refuses a definition that holds it
with the same reason. BPMN, Compensation, ReadLine, HumanReview, RunEtl and RunRules each say so themselves until
they run. A host capability a module needs (managed recurrence for Timer and Cron, an HTTP edge for HttpEndpoint, a
task journal for CreateUserTask) is checked the same way by the module that needs it. A capability that only a
starting trigger needs (stored event starts for an Event that starts runs) is refused in the trigger index's
check, since availability covers the whole activity. `KernelUnsupportedSet`, the four `kernel-installed-*` sets
and the activity checks in `KernelHostCapabilities` are removed.

### 3. A generic wait and trigger contract

**Waits.** An activity suspends with its state and one or more waits. The engine knows four waits and nothing
about who uses them:

| Wait | Means | Used by (examples) |
|---|---|---|
| `Wait.On(key, matchStamp = null)` | An event published on a key, with an optional stamp for prepared delivery | Event, HttpEndpoint, CreateUserTask, any module |
| `Wait.For(delay)` / `Wait.Until(instant)` | Time passing | Delay |
| `Wait.ForRun(request)` | The end of a run this activity starts | DispatchWorkflow, a bulk dispatch composite |
| `Wait.ForJob(type, arguments, timeout)` | The result of a [background job](../architecture/job-workers.md#a-job-of-a-module) that a module registers | CreateUserTask's task journal, any module |

If `Wait.ForJob` omits its timeout, the host uses five minutes. An explicit timeout must be positive
and takes precedence. It limits each attempt from the moment a worker starts it. Time waiting for a worker, and time that no
host runs, does not count. A second wait, such as `Wait.For(delay)`, limits how long the
activity waits, but does not stop the job.
The work handler receives the host's cancellation token.

The first wait that arrives resumes the activity with its payload; the engine withdraws the others. A resumed
activity may suspend again. When a waiting activity is cancelled, the engine withdraws its waits and calls
`OnCancelled` with its state, so the module can release what it holds outside (close a task, free a reservation).

**Keys are the module's.** A key is an opaque string of at most 256 UTF-8 bytes with its prefix, as an event name
is today; the tenant scope does not count.

- Its first segment is a **key prefix** (`http`, `event`, `user-task`, `acme-orders`). A module declares its
  prefix once (`services.AddActivityKeys("acme-orders")`), the registry keeps prefixes unique, and each of the
  module's activity registrations names the prefix it uses.
- The engine reads the prefix and nothing after it. It refuses a wait or a publish from an activity on a prefix
  its registration does not name.
- The module decides what the rest of the key means, encodes its own separators, and builds the same key on both
  sides: the activity when it waits, the module's edge when it publishes.
- The kernel scopes every key to the tenant itself. Modules in one process are trusted code: the prefix rule
  prevents accidents between modules and is no security boundary between them.

Examples of what moves to the owner of the prefix:

- The HTTP module owns route templates, matching, the resolved-path key, the hashing of long paths and the stamp of
  a prepared wait (`HttpRoutes`, `HttpRouteTemplate`, `HttpRouteMatcher`, `HttpFields` move to `extensions/Http`).
- The event activities own the key of an event name with or without a correlation id (#6728).
- The UserTasks module owns the task key and the open, accept and settle steps of its journal.

**Prepared waits.** The wait registration retains an optional opaque match stamp. A module that handles prepared
ingress supplies its bounded candidate keys, detached inputs and required stamps to the existing prepared-delivery
path. It may probe a key without delivering. Admission checks every matched wait against the required stamp in the
same transaction that records the selected cohort. An unstamped probe requires an empty match set. An incompatible
wait refuses the whole admission, and replay uses the committed receipt. HTTP computes the stamp from its canonical
template and supplies its own literal and resolved candidates. The kernel compares stamps and knows no route rules.

**Publishing.** A module's edge reaches runs through one service, `IWorkflowEvents`:

- `PublishAsync(key, payload, options)` delivers to every wait on the key and starts a run for every start
  registered on it by publish. An event id makes repeated publishes harmless. The retention option specifies how
  long the event is kept for a wait that arrives late.
- `RequestAsync(key, payload, options)` reaches the one receiver of the key, a start reached by request or a
  wait, and returns the run's first reply. Options include an event id, a deadline, and whether the reply may be
  released before the turn that wrote it is committed. The answer (`EventReply`) carries the reply item, run ID
  and terminal status for runs that end without a reply (finished, faulted, cancelled). It also reports a missing
  receiver, elapsed deadline, a lost host, or a retryable refusal (rate limited, busy or inbox full) with the
  time to retry.

Both sit on the kernel's existing mechanism: the turn's subscribe, unsubscribe and publish, and the ingress's
event target, start and request. They reuse the existing event and start persistence model.

**Effects.** Besides its result, a transition may carry effects. The set is closed and names no activity:
`Effect.Publish(key, payload)`, `Effect.StartRun(request)` for a detached run, `Effect.Reply(item)` to the caller
that awaits this run, `Effect.StartJob(type, arguments, timeout)` for a background job nobody waits for, and
`Effect.Exit(outcome)`, which ends the enclosing reusable-activity body on that outcome. `HttpSendEffect` and
`EmailSendEffect` are removed: an activity that calls out does so itself, as background work with the effect key
(rule 5).

**Runs an activity starts.** A `RunRequest` names its workflow through an input the class declares as a workflow
reference (`[ActivityInput(WorkflowReference = true)]`). Publication and the test-run compiler pin the selected
version for any such input, which replaces the mapper's knowledge of DispatchWorkflow's test-run child. The engine
resolves a run request through the node's pinned references and the served set, as it does for Dispatch today.

**Start triggers.** A trigger is an activity marked `[TriggerActivity]`. One that sits where a run can begin
starts runs; anywhere else it waits. The module that owns a trigger owns its keys and its conflicts through a
**trigger index** (`ITriggerIndex`), one per module:

1. **At publication** the kernel collects every activity of the index's activity types in the workflow, wherever
   it sits, with its literal input values, the keys of every bound input (including literal null and expression
   bindings), and whether it starts a run. It hands the index the candidates and the triggers already served,
   without those of the slot being replaced, and
   the index alone decides what conflicts: an unreadable cron expression, two starts
   on one route, a start and a wait on one route shape, two waits whose templates overlap and read differently.
   The kernel enforces no uniqueness of keys and records nothing to detect conflicts. It runs the check twice:
   once before publication, for a good message early, and again inside the transaction that moves the slot, over
   that transaction's view of every active slot, as the route check runs today where hosts share publication
   state (`KernelPeerRouteGuard`, `EfWorkflowActivationSwitch`). So two such hosts cannot both commit publications
   that conflict.
2. **For each trigger that starts a run** the index also answers its **start key** and how the key is reached,
   one of three ways (below), with the recurrence for a key reached by recurrence. A trigger that only waits gets
   no start key. Its activity builds its wait key when it runs.
3. **When the served set changes**, and on every host start, the kernel hands the index the served triggers of its
   activity types, their start descriptions, and an opaque binding for each request start. The index builds its
   projection from this snapshot. A host-local generation orders applications on that host. The HTTP module
   rebuilds its route table, the Scheduling module updates its own index, and the event activities need no
   projection. The generation does not establish a start's identity.
4. **When the outside world calls**, the module matches the call in its index and requests or publishes on the key.

The index says how each start key is reached, so the kernel sets up only what that way needs. Each way exists
today:

- **By request** (an HTTP route). The kernel resolves the key in its served set, in memory, and starts the run
  directly with the payload as its trigger, as an HTTP start does today (`KernelHttpRequestHandler`: a start with
  the definition and executable labels from birth, prepared-start protection and the run's id in the reply).
  The module passes the opaque binding it matched from its index. The kernel checks the exact tenant, key, slot,
  activation, slot revision, executable and trigger node represented by that binding. Replacing the matched
  start returns "no receiver"; changing an unrelated slot leaves that binding valid. A host with persisted
  publication fencing applies the existing slot and source checks at admission as well. Route lookup stays
  in memory and needs no stored event-start registration. Host-installed starts carry their own exact binding.
- **By recurrence** (Timer, Cron). The occurrence starts the run on the path managed schedules use today: the
  schedule actor offers the occurrence, the runtime accepts it in its own transaction and starts the run, under
  the publication's claims (`ScheduleActor`, `KernelScheduleAuthority`, `RuntimeManagedScheduleActors`). The
  kernel stages the schedule's control and its claim in the transaction that moves the slot, from the key and
  recurrence the index answered, as it does today; the module does not set them afterwards. It needs a host that
  takes managed schedules, which the Scheduling module checks through availability.
- **By publish** (an Event, or any module's own `PublishAsync`). The kernel registers the start with the stored
  start registration that event starts use today (`KernelEventPublication`, `KernelEventPublicationRelay`); every
  workflow registered on the key starts. It needs a host whose store takes event starts; on a host without it
  the module refuses, in `Check`, a trigger that starts a run, and an Event that only waits still runs. This
  check uses fixed capability flags from host composition without reading a store or changing state.

**Recurring events (owner amendment, 19 December 2026).** A module can call `IRecurringEvents.SetAsync(key,
recurrence, revision)` on an ordinary registered event key. Each occurrence publishes to that key in the bound
tenant. The same occurrence can resume matching waits and start matching published workflows, including a
workflow published after the module set the schedule. The module controls the schedule independently of those
workflows. `RemoveAsync(key, revision)` disarms it. Controls are ordered by revision, and the consumed timer,
publication and next timer commit together through the existing schedule actor.

Publication-owned recurring starts keep their own control identity and claim. The kernel stages both with the
slot from the module's trigger index. Standalone Set and Remove cannot change them. The Scheduling module owns
Timer and Cron, their validation, and a start key per definition and trigger, so a definition published again
keeps its schedule.

**Where a run can begin** is the composite's knowledge. A composite says which of its children a run may begin at
(`StartChildren`): Sequence answers its first child; Flowchart answers its entry nodes. The kernel walks from the
root through those answers and names no composite. A composite that starts at a trigger reads which child is
pending from its context (`CompositeContext.StartAt`).

**Reading waits.** `IWorkflowWaits` lets a module ask about a wait it caused: `FindAsync(runId, waitId)` answers
that the wait is live, that it was resumed and by which event id, or that it is gone. Keeping the resumed answer
is opt-in per key prefix (`AddActivityKeys(prefix, tracksResumption: true)`); for every other wait nothing is kept
once it resumes. For a tracked prefix the engine keeps the answer until the module calls
`AcknowledgeAsync(runId, waitId, eventId)`, keeps the run from deletion until then, as it does for user tasks
today, and faults a new wait on that prefix when the run's live waits and unacknowledged answers on it together
number 64. An acknowledgement that names another event id than the one that resumed the wait changes nothing.
A wait id stays the same while its activity suspends again on background work. A second, different event for
a resumed wait is ignored. A module uses this to reconcile its records with the run after a crash. The UserTasks
journal needs it to tell a completed task from an orphaned one.
An activity on a tracked prefix can ask `Wait.ForJob(type, arguments, timeout, opensTrackedWait: true)` to open a
tracked event wait. Its committed state reads as `Opening` until its work settles and the tracked event wait is
installed. The event wait keeps the public id while work and event delivery each use their own physical id. Opening
work counts toward the limit. A retained wait on a parked actor reads as `Parked`; the module can hold the delivery
until the wait returns to `Live`. Workflow Runtime retains exact acknowledgements through host restarts and allows a
module to acknowledge a resumed wait after its actor has finished.
Test runs list a run's live waits and deliver a payload to one by id, for waits whose prefix was declared with
`AllowsTestDelivery`. That replaces the Event-only knowledge of `TestRunWaits.cs`.

### 4. Contract rules

Every composite and every waiting activity meets these five rules, whoever wrote it. The engine enforces what it
can see and the conformance kit (section 5) checks the rest, for built-ins and third-party activities alike.

1. **Committed JSON state, a fresh object per callback.** Each callback runs on a new object, created through the
   registration in the service scope of the turn, with its inputs bound. Everything an activity needs in a later
   callback is in the state it hands back, which is a JSON value committed with the turn. A field set in one
   callback is gone in the next. The engine bounds the state's size. `IterationOf`, `StartChildren`, `MigrateState`
   and `MigrateStructure` are called on an object without bound inputs and use no services.
2. **Deterministic replay.** A composite's callback is a function of its committed state, the child event it
   receives and its inputs as evaluated for that callback. It reads no clock, no random source and no service
   whose answer can differ on a second run. Run twice from the same commit, it schedules the same children with
   the same tags and leaves the same state. Inputs are evaluated again at each callback and can change between
   callbacks when a variable changed; a value that must stay fixed for the activity's life goes into its state at
   the first callback. A waiting activity's callback returns the same waits and state for the same inputs, state
   and payload.
3. **An iteration path for effect keys.** A composite that runs a child more than once answers `IterationOf`: a
   value from its committed state that two activations of one child never share and that a replay cannot reorder
   (a loop index, a round and token). The engine builds each activation's iteration path and effect key from these
   answers (ADR 0099, section 7). A composite that runs each child once answers nothing.
4. **Versioned state.** Committed state carries the state version of the class that wrote it (`StateVersion`,
   default 1). A class that changes its state's shape raises the version and implements `MigrateState`, which turns
   state of another version into the current shape; the engine calls it before the next callback of a running instance. A class
   that cannot read a version faults that activity with a named code and leaves the instance recoverable. Moving a
   running instance to another workflow version asks each live composite to carry its state across
   (`MigrateStructure`); a composite that does not implement it refuses the move. Sequence, If, Parallel, ForEach,
   ParallelForEach and While implement it with the rules `StructuredMigration.cs` holds for them today.
5. **At-least-once side effects with idempotency.** Any callback, and any background work, can run more than once.
   An effect on the outside world carries the activation's effect key where the receiver looks for a repeat (an
   `Idempotency-Key` header, a `Message-ID`); a module's own stores treat a repeat with the same key as done. The
   kernel repeats nothing it has committed and drops nothing.

### 5. The contract

One package holds everything an activity author needs. It has no reference to the kernel, the foundation, the
engine or a store. It is `Elsa.Activities.Core`, namespace `Elsa.Activities`. It
takes over the declaration attributes and leaf types of `Elsa.Activities.Runtime.Core` and the authoring surface of
`Kernel.Native`.

**Kept from today, moved into the package.** `IActivity`, `Activity<TResult>`, `ActivityTransition` (complete,
suspend, fault, cancel), `ActivityFault`, `StatefulActivity<TResult, TState, TEvent>`, and the attributes
`[Activity]`, `[ActivityIgnore]` (added 2026-12-29), `[ActivityInput]`, `[ActivityInputOption]`, `[Output]`, `[Required]`, `[ActivityOutcome]`,
`[ActivityValueOutcomes]`, `[ActivityChildSlot]`, `[ActivityStructure]`, `[ActivityConnection]`,
`[ActivityPalette]`, `[RefusesSecretBinding]`, `[Version]`, `[TriggerActivity]`, `[ActivitySideEffectProfile]`
and `[Background]`.

**Removed.** `[ReplacesActivityType]` (no compatibility), `[ResumeTarget]` and `ActivityBookmarkRequest` (waits
replace them), `[BackgroundExecutionSafe]` (`[Background]` replaces it), `StructuralActivity` and the old core's
structural protocol (`IRuntimeStructuralActivity` and its companions in `Elsa.Workflows.Runtime.Core`).

**New or changed.** Each row is one type; every member is listed.

| Type and members | Why it exists |
|---|---|
| `ActivityAttribute.Type` | The declared type key. Replaces the `ActivityType` constant convention and the CLR-name fallback. |
| `ActivityInputAttribute.WorkflowReference` (new member) | Marks an input that names a workflow the activity may start, so publication and test runs pin it for any activity. |
| `ActivityDescriptor`: `Type`, `Version`, `Kind` (leaf, composite, waiting), `Inputs`, `Outputs`, `Outcomes`, `Slots`, `Structure` (kind and schema version), `IsTrigger`, `SideEffects`, `Background`, `Presentation` (name, category, description, icon) | The one description of an activity that the toolbox, publication and the kernel read. Its members are what those three read today from attributes, the catalog and marker types. |
| `ActivityRegistration`: `Descriptor`, `Create(IServiceProvider, ActivityInputs?)`, `ProvidedBy` (the class or the source), `Unavailable` (reason or null), `KeyPrefix` (or null), optional `BeforeExecution` and `UsesInvocationIdentity` | One registered activity: what it is, how to make one, whether this host runs it, and which keys it may use. |
| `IActivityRegistry`: `All`, `Find(type, version)` | The single resolver. Two members because readers either list or resolve a pin. |
| `ActivityInputs`: `Values`, `Get<T>(key)` | The input values that the factory of an activity without a class receives. |
| `IActivitySource`: `Activities()` | Lets a module register activities that are data. One member. Named apart from the design catalog's existing `IActivityProvider`. |
| `AddActivity<T>(configure)` with `UnavailableWhen(reason)` and `UsesKeys(prefix)`; `AddActivitySource<T>()`; `AddActivityKeys(prefix, allowsTestDelivery, tracksResumption)`; `AddJob<TArguments, TResult, THandler>(type, retry)`; `AddTriggerIndex<T>()` | The registration calls. One per thing a module can contribute. |
| `ActivityExecutionContext`: `RunId`, `ActivityId`, `IterationPath`, `Attempt`, `EffectKey`, `CancellationToken` | What a callback may know about where it runs. Services come through the constructor, so the context names none. `Http`, `Scripts` and `Decisions` are removed from it. |
| `ActivityPreExecutionCheck` and `ActivityPreExecutionContext` | Lets a registration refuse execution using compiled binding origins, protection and closed-scope facts, explicitly selected unprotected literals, and explicitly selected compiled metadata. It has no invocation services and never receives evaluated inputs. The host applies the refusal before hydrating or snapshotting inputs, including retry and recovery. |
| `IActivityInvocationIdentity.Current` | An opt-in service derived from the exact executable node, authenticated subject and ordinary tenant scope. It is unavailable when the host cannot verify the identity or the invocation has ended. The activity must check its own permission at invocation time. |
| `CompositeActivity`: `Execute(context)`, `OnChildCompleted(context, child)`, `OnChildFaulted(context, child)`, `IterationOf(state, child)`, `StartChildren(structure)`, `PrepareRetry(state, child)`, `StateVersion`, `MigrateState(fromVersion, state)`, `MigrateStructure(move)` | The composite callbacks the engine already calls, made public. A composite that completes with a value derives from `CompositeActivity<TResult>`, so the catalog knows its type; without one the engine refuses a result. `StartChildren` replaces the kernel's walk of Sequence and Flowchart. Under ContinueWithIncidents a faulted child is reported through `OnChildCompleted` with outcome `Faulted`, and `OnChildFaulted` is not called (decision 3). `PrepareRetry` is today's internal `IInterventionParent`: it returns the state from which one faulted child can run again, and a composite without it does not offer a retry of a child. The last three carry rule 4. |
| `CompositeContext`: `ActivityId`, `Children(slot)`, `Structure<T>()`, `Input(key)`, `GetState<T>()`, `SetState<T>(state)`, `Schedule(child, tag, variables)`, `Running` (each activation with its tag), `Cancel(activation)`, `Complete(outcome, result)`, `Fault(fault)`, `Record(entry)`, `StartAt` | What a composite may ask of the engine. `Children` and `Structure<T>` replace the engine's `Node`, so a composite reads its own slots and its own compiled structure and no one else's. `Input(key)` evaluates one of the composite's own inputs when it needs it, which is how Switch reads a case's condition (a structure-owned input, spec 071). `Schedule` takes the variables one activation of a child sees (a loop's item and index). `Complete` cancels children still running, which replaces `Join`. `Record` adds a line under the activity's own name to the run's history, which Flowchart uses for joins. |
| `ChildCompleted`: `Activation`, `Child`, `Outcome`, `Result`, `Tag`; `ChildFaulted`: `Activation`, `Child`, `Fault`, `Tag`; `ChildActivation` (new): `Child`, `Tag`, `Variables` | What a callback is told about a child. The first two exist today in `Authoring.cs`; `Activation` is today's `Frame` and tells two live activations of one child apart. `ChildActivation` replaces the three loose parameters of `IterationOf`. |
| `StructureMove`: `From<T>()`, `To<T>()`, `State` | What `MigrateStructure` receives: the composite's compiled structure before and after, and its state. It answers the new state or a refusal. |
| `StatefulActivity` additions: `StateVersion`, `MigrateState(fromVersion, state)`, `OnCancelled(context, state)` | Rule 4 for waiting activities, and the cancellation notice of section 3. `Suspend(state, waits)` already takes the state. |
| `Wait`: `On(key, matchStamp = null)` with an optional match deadline, `For(delay)`, `Until(instant)`, `ForRun(request)`, `ForJob(type, arguments, timeout)` with an optional tracked opening | The four things an activity can wait for. The stamp is opaque to the engine and checked on prepared delivery. A match deadline ends eligibility without waking the activity. |
| `Effect`: `Publish(key, payload)`, `StartRun(request)` with an optional allocated child-id result member, `Reply(item)`, `StartJob(type, arguments, timeout)`, `Exit(outcome)` | What a transition can ask besides its result. A detached child id or detached job start commits with the originating turn. |
| `RunRequest`: `Workflow` (the value of a workflow-reference input), `Input`, `CorrelationId` | A run to start. The correlation id is what #6723 needs. A run an activity waits for is cancelled with its parent; nothing turns that off (spec 1245 FR-028). |
| `RunEnded`: `RunId`, `Status`, `Output`, optional `Terminal` | The payload of `Wait.ForRun`. A recorded fault receipt supplies the exact child's committed incident count, bounded incident ids, and truncation flag. |
| `JobType<TArguments, TResult>(name)`; `IJobHandler<TArguments, TResult>`: `RunAsync(arguments, context, cancellationToken)`; `JobContext`: `RunId`, `ActivityId`, `WaitId`, `EffectKey`, `Attempt`; `JobRetry(isSafe)`: `MaxAttempts`, `FirstDelay` | A background job of a module: it runs after the turn that asked for it is committed, at least once, and for `Wait.ForJob` its result resumes the activity. This is how a module does durable work between two waits. A failed job runs again only when its `JobRetry` calls the failure safe. |
| `IWorkflowEvents`: `PublishAsync(key, payload, options)`, `RequestAsync(key, payload, options)`; `PublishOptions`: `EventId`, `KeepFor`; `RequestOptions`: `EventId`, `Deadline`, `ReplyBeforeCommit`, `ServedStart` (optional opaque binding for a request start); `EventReply`: `Status` (replied, ended, no receiver, timed out, host lost, refused), `Item`, `RunId`, `RunStatus`, `Refusal` (rate limited, busy, inbox full), `RetryAfter` | How a module's edge resumes waits and starts runs, and how it answers a caller synchronously with everything the HTTP edge maps to a response today (`KernelHttpEdge.Answer`). |
| `IWorkflowWaits`: `FindAsync(runId, waitId)`, `AcknowledgeAsync(runId, waitId, eventId)`; `WaitStatus`: `State` (opening, live, parked, resumed, gone), `EventId` | Lets a module reconcile its own records with a run. |
| `IRecurringEvents`: `SetAsync(key, recurrence, revision)`, `RemoveAsync(key, revision)`; `Recurrence`: `Interval` or `Cron` | Ordinary recurring publication on a registered event key, including waits and published starts. Managed recurring starts use separate controls staged from `TriggerCheck`. |
| `ITriggerIndex`: `KeyPrefix`, `ActivityTypes`, `Check(candidates, served)`, `ApplyAsync(triggers, generation, cancellationToken)`; `ServedTrigger`: `Definition`, `Workflow`, `ActivityId`, `Type`, `LiteralInputs`, `BoundInputs`, `StartsRun`, `Start` (the resolved start description when served), `ServedStart` (the binding when reached by request); `TriggerCheck`: `Starts` (per trigger that starts a run: its start key, how it is reached: request, recurrence or publish, and the recurrence when it has one), `Refusals` | Lets a module own the indexing and conflicts of its triggers and waits. Waiting triggers reach `Check` with `StartsRun` false. The check is pure given its arguments and fixed host configuration, so it can run inside the slot transaction. `ApplyAsync` is idempotent and ordered by the host's snapshot generation. |

**Left out on purpose.** The engine has no input inbox, and it cannot send a message to a running composite.
StateMachine is cut from release 1; when it returns, it needs a contract addition for both, decided then.

A second package, `Elsa.Activities.Testing`, holds the **conformance kit**: `ActivityConformance.Check<T>(scenario)`
runs a scripted scenario against an activity class and fails when a rule of section 4 is broken. It makes a new
object for every callback, round-trips the state through JSON between callbacks, runs each callback twice and
compares, checks that no two activations of a child share an iteration path, and checks that a raised
`StateVersion` reads the previous version's recorded state. Every built-in passes it in its own test project.

**The compiled node.** The engine consumes a node as publication already compiles it (spec 071): type key, version,
input bindings, child slots by name, the variables the node's scope declares, the activity's compiled structure as
an opaque payload with its kind and schema version, pinned workflow references, and output captures. The engine
opens a node's declared variable scope itself, so Sequence and Flowchart do not handle variables.
`NativeExecutableMapper` keeps the translation of bindings, scopes, captures and reusable-activity boundaries, which
names no registered activity, and loses the rest. A composite reads its own structure payload through
`CompositeContext.Structure<T>()`; its design-side structure handler (`IActivityStructureHandler`) stays in its
module and is the only writer of that payload.

## Impact and cost

Sizes are relative: S is days, M is one to two weeks, L is more, for one engineer with review.

| Area | Change | Size |
|---|---|---|
| Contract (`essentials/src/Activities/Runtime/Core` → `Elsa.Activities.Core`; new `Elsa.Activities.Testing`) | New package and kit; `Kernel.Native` authoring surface (`Native/Activities/Authoring.cs`, the composite part of `Native/Model/Authoring.cs`) moves in | M |
| Native model (`essentials/src/Workflows/Runtime/Native/Model`) | `Activities.cs` (907 lines) and `Native/Activities/*.cs` (about 730) move into module classes, except the reusable-activity boundary; `ActivityCatalog.cs` deleted; `NativeModel.cs` loses its trigger and effect switches and its `typeof` checks for CreateUserTask and EvaluateDecision; `HttpRoutes.cs`, `HttpRouteTemplate.cs`, `HttpRouteMatcher.cs`, `HttpFields.cs`, `Schedules.cs`, `StartTriggers.cs`, `UserTaskWaits.cs`, `TestRunWaits.cs` leave; `StructuredMigration.cs` and `Incidents.cs` lose their per-type branches; `Build.cs` builds nodes by type key | L |
| Mapper (`KernelHost/NativeExecutableMapper.cs`, `NativeActivityShapes.cs`, `InstalledActivities.cs`, `NativeMappingRefusedException.cs`) | Per-activity rules, shapes and the hosted bridge deleted; the generic binding translation stays | L |
| Kernel host (`KernelHost/KernelHttpEdge.cs`, `KernelScheduleAuthority.cs`, `ScheduleActors.cs`, `KernelEventPublication.cs`, `KernelHostCapabilities.cs`, `KernelActivationCoordinator.cs`, `KernelServing.cs`; `KernelHosting/KernelHttpRequestHandler.cs`; `KernelInProcessHosting/KernelToolbox.cs`, `KernelPublishedRunDispatcher.cs`, `KernelDirectTestRunDispatcher.cs`, `KernelEventPublicationRelay.cs`, `KernelUserTaskRuntime`) | The HTTP edge and request handler move to the HTTP module on `IWorkflowEvents`; managed schedule authority stays with the publication transaction and `IRecurringEvents` provides standalone recurrence; the coordinator calls trigger indexes and sets up each start key the way its index names; the first-burst check reads descriptor traits; toolbox sets come from the registry | L |
| Activity modules (`essentials/src/Activities/{ControlFlow,Sequence,Flowchart,Graph,Primitives,Scheduling,Scripting,DispatchWorkflow}`, `extensions/Http/src/Activities`, `extensions/UserTasks`, `extensions/Decisions`) | Each class gains its twin's behaviour, a type key and conformance tests; the dead structural methods of the old core's protocol are deleted | L |
| Modules that do not run yet (`extensions/Bpmn`, `essentials/src/Activities/Compensation`, `extensions/Agent`, `extensions/Etl`, `extensions/Rules`, ReadLine in Primitives) | Each declares itself unavailable | S |
| Studio descriptors and toolbox (`essentials/src/Activities/Design/Reconciliation/Clr`, `Activities/Design/Core`, `Activities/Design/Api`, `Workflows/Design/Core`) | One reconciliation source over the registry replaces the CLR assembly scan for activities; catalog rows are keyed by declared type keys; availability reasons come from registrations. The Studio client reads the same catalog API and needs fixture updates for the new keys | M |
| Publication (`essentials/src/Workflows/Publishing`) | Checks nodes against registry descriptors; the `elsa.clr-activity` consumer key gives way to the type key and version; workflow-reference inputs are pinned generically | M |
| Elsa 3 converter (`extensions/Elsa3/src/Mapping/ActivityMap/Elsa3BuiltInActivityMap.Entries.cs` and `Elsa3ActivityTarget.cs` on `initiative/3052-elsa3-to-elsa4-conversion`) | `CatalogActivity` targets change from CLR full names to declared type keys (about 20 constants and their fixtures), in the initiative's main sync that takes slice 2; converted definitions stop being refused for twin gaps | S |
| Tests and conformance corpora (`essentials/tests/ActorFoundation/Native/Run`, `essentials/tests/Workflows/Runtime/{Native,KernelHost}`, the graph corpus, `essentials/tests/ActorFoundation/{Runtime,Store}`, `e2e-tests`, the UX acceptance journeys) | Fixtures rekeyed; `Mapping*Tests`, `InstalledActivityTests`, `MappedClrCatalogAliasTests` and `CatalogChecks` replaced by registry and conformance tests; the HTTP, schedule and user-task checks move with their modules and keep their scenarios | L |
| Docs (`docs/architecture/definitions-on-the-kernel.md`, `KernelHost/README.md` and `EXTENSION_POINTS.md`, `Native/Model/README.md`, the GitBook pages on custom activities, root `EXTENSION_POINTS.md`, the glossary) | Rewritten around the one contract; a "write a leaf, a composite, a waiting activity" guide | M |

**Stored data.** Pre-GA installations publish their definitions again after the type keys change, and instances
that are running across a slice that moves their activity are not carried. No rekey tool is built. The owner
confirmed this as part of the decision that no compatibility is kept.

**Risks.**

- *User tasks.* The exact-acceptance protocol of `UserTaskWaits.cs` is the hardest move. Today the module reads the
  run's checkpoint to prove a wait is live or a completion was consumed, the engine keeps a consumption record
  after the activity completes, and an acceptance is stored on the wait before it resumes. On the contract this
  becomes: the accepted completion resumes the activity, which suspends again on settle work; `IWorkflowWaits`
  answers the proof; `OnCancelled` closes the task. The checks in `NativeUserTaskWaitChecks` are ported, and every
  scenario they hold must pass before 4.0 GA (decision 5).
- *Performance.* The engine creates built-ins through the registration's factory instead of
  `Activator.CreateInstance` on a known type. The published-execute database budget tests
  (`KernelPublishedExecuteTests.DatabaseCost`) and the per-activity CPU measurements gate each slice; a
  registration caches its factory and input binders.
- *Determinism is partly on trust.* The engine cannot prove a third-party callback is deterministic. The kit
  catches the common breaks; the rule is stated in the guide.
- *HTTP.* The HTTP start path carries protections added one by one (#6350). Slice 7 moves the edge and keeps the
  kernel's direct start underneath, and its done-when is the existing HTTP checks.

## Slice plan

Each slice merges on its own, leaves `main` green and removes part of the problem. Until slice 10, a registration
of a built-in may name its Native twin as its implementation; that bridge is internal and shrinks with every slice.

| # | Slice | Done when | Held gaps that become its acceptance tests |
|---|---|---|---|
| 1 | **Contract and conformance kit.** The contract package with every type of section 5, the kit, and an architecture test that the contract references no kernel package. No behaviour changes. | A sample leaf, composite and waiting activity pass the kit in a test project; the architecture test passes; the package's public API baseline file is committed. | — |
| 2 | **Registry, type keys, versions, availability.** The registration calls, `IActivityRegistry`, `IActivitySource`; every built-in and module activity declares a type key; the toolbox and publication read the registry; the version rule of section 1; modules declare themselves unavailable. The Elsa 3 converter is rekeyed in the initiative's main sync that takes this slice. | `NativeActivityCatalog.Unsupported` and the toolbox sets are gone; a module's declaration hides its activity and refuses its publication with the module's reason; a node pinned to an earlier minor version runs and one pinned to an unregistered major is refused; fixtures use declared keys. Closes #6757. | — |
| 3 | **Leaves run from the registry.** The engine creates registered leaves itself, with credential and connection inputs, background placement and the descriptor traits. Built-in leaves that send no effect (WriteLine, WriteLines, Fault, Inline, Break, RunJavaScript, EvaluateDecision, SendHttpRequest) merge into their module classes. `HostedActivity` and `InstalledActivities` are deleted. | A third-party leaf with a credential input and one with background placement and a timeout outcome run with tests; the first-burst check reads traits and its tests pass; no twin of these eight remains. | #6725 (Send HTTP Request body and headers read in the class's shape) |
| 4 | **Composites through the contract.** `CompositeActivity` is public; the compiled node carries slots, declared variables and opaque structure; Sequence, If, Switch, For, ForEach, While, Do and Parallel are one class each; `StartChildren`, `PrepareRetry` and the state rules are live. | A third-party composite registers and runs with tests; the mapper, `StructuredMigration.cs` and `Incidents.cs` name none of these eight; each passes the kit; Parallel's mutation-test flag reaches it on a test-only path outside the public contract. | #6726 (Switch in MatchAny mode and a mode chosen by an expression); #6727 (incident strategy at the child-fault boundary, as decision 3 maps it) |
| 5 | **Flowchart through the contract; the reusable-activity boundary as engine vocabulary.** Flowchart uses slice 4's composite engine contract from its own package. Complete is a registered leaf. The existing exit effect executes `Effect.Exit` in this slice. | The graph corpus passes unchanged; the mapper holds no Flowchart rule; the kernel's only named constructs are the intrinsics and the boundary; Flowchart's mutation-test flags (`CompositeContext.Flawed`) reach it on a test-only path outside the public contract. | #6726 (FlowSwitch in MatchAny mode) |
| 6 | **Generic waits and effects.** `Wait`, `Effect`, `IWorkflowEvents`, `IWorkflowWaits`, background jobs, key prefixes, workflow-reference inputs; Event, PublishEvent, Delay and DispatchWorkflow are one class each with module-owned keys; event start keys reached by publish through a trigger index; test runs deliver to waits generically (`TestRunWaits.cs` leaves). | A third-party waiting activity registers, waits on its own key, is resumed through `IWorkflowEvents`, is refused on another module's prefix and survives a restart, with tests. The event start checks pass. The generic contracts can integrate before the HTTP and User Tasks ports. #6782 stays open until both ports are independently verified on `main` and the engine's switches hold only the four waits and five effects. | #6728 (event correlation id in the key); #6722 (Dispatch Output, Status and child id); #6723 (correlation id on the child; the cancel policy is removed, spec 1245 FR-028); #6721 (Bulk Dispatch Workflows as a module composite over `Wait.ForRun`) |
| 7 | **HTTP owned by its module.** Start keys reached by request; routes, templates, matching, fields, the edge and the request handler move to `extensions/Http`; HttpEndpoint and WriteHttpResponse are one class each. For 4.0 GA, uploaded files reach the workflow as bounded, inline durable File values under [spec 1247](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1247-http-file-upload/spec.md). The HTTP module owns parsing, configured request and per-file limits, and upload refusals. External file storage is deferred. | #6783 moves every live caller to the module and removes the old execution path in the same change. The kernel packages contain no workflow HTTP type, policy, or module dependency. The HTTP module owns outbound SendHttpRequest and the request and response behavior of inbound, held, and Test Run paths; the HTTP route, overlap, template, wait, prepared-start and owner-loss checks pass from the module with the same responses, including the three retryable refusals with their bodies (rate limited 429; busy and inbox full 503); a request matched against a served slot the kernel no longer serves is still refused as today; `served` in `Check` includes the workflows a host installs itself (revision 0), and the check also runs when a slot is reverted. | #6729 (whole Request, headers and query); #6724 (form files and the four upload checks at the module's edge) |
| 8 | **Schedules owned by the Scheduling module.** Timer and Cron are one class each. The module's trigger index provides the recurrence for a publication start. The kernel's managed schedule path stages its control and claim with the slot. `IRecurringEvents` uses the same durable scheduler for independent ordinary event publications. | The kernel packages name no Timer or Cron. Schedule authority, reconciliation and managed-schedule tests pass. A republish keeps its schedule. A rolled-back replacement leaves the old control and claim in force and arms no candidate start. Standalone interval and cron schedules use revision-ordered Set/Remove and, after restart, deliver once to an existing wait and a subsequently published matching start. | — |
| 9 | **User tasks owned by the UserTasks module.** CreateUserTask is one class on `Wait.On`, `Wait.ForJob`, `OnCancelled` and `IWorkflowWaits`. | #6785 moves every live caller to the module and removes the old execution path in the same change before 4.0 GA. Every scenario of `NativeUserTaskWaitChecks` passes in its ported form; a finished run is kept from deletion until the task journal confirms; the wait id stays the same across the open-work resume; a second, different completion is ignored; the limit of 64 counts live waits plus unacknowledged answers; a stale acknowledgement changes nothing; the kernel packages contain no user-task type. | — |
| 10 | **Delete and close.** Decisions uses the public registration check and invocation identity service. The twin bridge, `NativeActivityCatalog`, `NativeActivityShapes`, the classes left in `Native/Activities`, the remaining mapper rules and `Elsa.Activities.Runtime.Core` are deleted; an architecture test holds that no kernel package references an activity package or contains an activity type key; docs are rewritten. | #6760's done-when list holds, each line with a test. | Every gap above passes on the final model |

Order: 1, then 2. Slices 3 and 4 can run in parallel after 2. Slice 5 needs 4. Slice 6 needs 3 and 4 and preserves
the exit effect whichever lands first. HTTP (#6783) and User Tasks (#6785) proceed in parallel against the working
slice 6 contracts. Schedules (slice 8) also use those contracts.

Slice 6 proves that a host without stored event starts still runs an Event used as a wait and refuses the same
activity when it starts a run. Slice 7 proves that a stale request cannot start a replaced binding, including a
replacement at the same numeric revision in a different slot, and that unrelated slot changes preserve the
matched start. The same slice proves that the HTTP index distinguishes missing, computed and literal-null
bindings. A prepared cohort with any incompatible match stamp is refused in full, with no sibling delivery.

## Consequences

- The kernel names no registered activity type. A new activity, built-in or not, never needs a change in a kernel
  package.
- A module can ship a composite or a waiting activity. Bulk Dispatch, BPMN and Compensation can each arrive as a
  module.
- Seven of the nine held gaps disappear with the twin they came from, and the two others get a place in the plan.
- The contract becomes public API at GA. Its rules are stricter than a leaf author is used to, and the guide and
  the kit carry that.
- Activity authors change `using` lines and add a type key once. Definitions are published again. Both are
  acceptable before GA and would be breaking after it.
- The kernel shrinks by roughly 4,000 lines that move to modules or are deleted.
- The kernel keeps three generic services it already has in another form: events on keys, recurring events and
  direct starts. Modules reach them through the contract, built-in and third-party alike.

## Alternatives considered

1. **Keep the twins and only rekey the catalog (#6757 as filed).** Moves the deny-list out and keeps `Runs` under
   declared keys. Rejected: the mapper and shapes stay, every new activity still needs a kernel change, and the
   gaps #6721–#6729 are the cost of exactly that arrangement.
2. **Generate the Native twin and its mapping from the designer class.** A source generator could emit the catalog
   and input rules. Rejected: behaviour cannot be generated, so composites and waits stay hand-written twice, and
   third parties still cannot add one.
3. **Extend the hosted bridge to composites and waits.** The kernel would call the host for every callback of an
   installed composite. Rejected: it keeps two contracts with a translation between them, hides the state and
   replay rules behind a bridge, and leaves built-ins special.
4. **Keep the Native class and attach the descriptor to it; delete the module classes.** Also one class per
   activity. Rejected: activities would live in the kernel's package, modules could not own their activities, and
   the descriptor attributes, structure handlers and services already sit with the module classes.
5. **Keep kernel-built trigger kinds and add a plug-in kind beside them.** Rejected: HTTP, schedules and user
   tasks would stay kernel knowledge, and a module's trigger would be a second-class path with less testing.
6. **Start every run through a stored start registration on a key.** One mechanism for HTTP, schedules and
   events. Rejected: an HTTP start is a direct start today with its own protections and no dependence on a store
   capability; routing it through stored registrations would add a lookup and a delay to every request and break
   hosts whose store takes no event starts.
7. **Write descriptors as separate manifests.** Rejected: a manifest drifts from its class, which is the twin
   problem again in a smaller form.
8. **Let activities keep in-memory fields between callbacks, with the engine snapshotting the object.** Simpler to
   write. Rejected: a restart or a move to another host loses or mis-restores such state, and migration of running
   instances needs state it can read.
9. **Do it after GA.** Rejected by the owner: the registration and wait contracts would be public by then, and
   changing them would break every host.

## Decided by the owner

The owner answered the five questions this ADR raised, each with the recommended option
([record](https://github.com/elsa-workflows/elsa-foundation/pull/6768#issuecomment-7547230857)).

1. **Contract package.** The contract uses the package name `Elsa.Activities.Core` and the namespace
   `Elsa.Activities`. `Elsa.Activities.Runtime.Core` is deleted in slice 10. The
   [GA naming decision](https://github.com/elsa-workflows/elsa-foundation/issues/2559#issuecomment-8117429503)
   aligns the package name with framework constitution §2.2 and ADR 0105's `Elsa.Actors.Core`.
   Stored type aliases retain the original names, including assembly identities inside closed generic types.
2. **Engine vocabulary.** The five intrinsics (SetVariable, SetOutput, SetCorrelationId, SetInstanceName, Finish)
   and the reusable-activity boundary (`GraphActivity`) are the engine's own constructs and are no registered
   activities. "The kernel names no activity type" excludes them.
3. **Incident strategy (#6727).** It is part of this epic and lands in slice 4. Under ContinueWithIncidents the
   engine records the fault as an incident, the faulted activity ends without an outcome so nothing after it runs,
   its composite is told through `OnChildCompleted` with outcome `Faulted`, sibling branches carry on, and the run
   ends Finished with its incident count.
4. **Stored data before GA.** No rekey tool is built and running instances are not carried across the slices.
   Preview installations publish their definitions again.
5. **User tasks (amended 15 December 2026).** The task journal protocol moves to the UserTasks module in
   #6785 before 4.0 GA. This supersedes the earlier fallback that deferred the move to 4.1. The HTTP and User
   Tasks ports each replace their kernel-owned execution path in the same change that switches the live callers.

## Related decisions

- [#6760](https://github.com/elsa-workflows/elsa-foundation/issues/6760) (decision and scope), #6757 (absorbed),
  #4229 (kernel program), #6664 and #3052 (the source of the held gaps).
- [ADR 0099](0099-clean-slate-execution-kernel.md): this ADR keeps its layers, turn contract, effect key
  (section 7) and host-neutral layer 3 (section 8), and makes the activity contract of layer 3 public.
- [ADR 0026](0026-activity-availability-policy-stack.md): a registration's unavailability is one layer of the
  availability stack.
- [ADR 0094](0094-agent-definitions-own-authored-content-and-providers-publish-activities.md): provider-published
  activities register through `IActivitySource`.
- [Spec 071](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/071-activity-owned-composite-structure/spec.md): activity-owned structure is the payload a
  composite reads at run time.
