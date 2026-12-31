# Workflows runtime engine host extension points

The per-project catalog of `Elsa.Workflows.Engine.Serving`, which serves a shell's publications on the clean-slate
engine. The [README](README.md) describes the serving rules and limits; this catalog lists what the project implements,
what it adds, and what it consumes. It also records what `Elsa.Workflows.Engine.Hosting` registers for
the runner (the secret mask and the connection admission), who names the workload class of a start, and how it selects the engine store, since that project has no catalog of its own.

## Composition

`WorkflowsEngineFeature` (`WorkflowsEngine`) is a public, inheritable shell feature with virtual
`ConfigureServices` and `PostConfigureServices`. It depends on `WorkflowsPublishing`. In
`PostConfigureServices`, after every other feature has registered, it:

- requires the `EngineServing` that `WorkflowsEngineHosting` or `WorkflowsRuntimeHosting` registers, and refuses the
  shell without it;
- registers the engine's activation coordinator, which the publication package leaves to its host, puts the engine's
  trigger extractor in the place of that package's default, and refuses a shell that registers any other
  implementation of either, naming it (constitution 2.6.2);
- preserves independent publication observers, including Studio's workflow library observer.

The feature also composes the activity registry. The catalog and the activation coordinator use its registrations and the
module's availability reason for the pinned activity version.

## Implemented replacement contracts

### `IWorkflowActivationCoordinator` *(Core contract — `Elsa.Workflows.Runtime.Core`; engine implementation here)*
- **Kind:** Replacement (one coordinator owns the activation lifecycle of every slot in a shell).
- **Implementation:** `EngineActivationCoordinator`, internal and scoped. It maps the executable (`NativeExecutableMapper`), checks
  routes and schedules over the serving set (`EngineServing`), moves the slot through `IWorkflowActivationSwitch` with
  schedule claims on a host that runs schedules, then serves. A mapping refusal fails at `Mapping`, a serving refusal at `ServingCheck`.
  `ServeActiveSlotsAsync` serves every active slot when a host starts.
- **Replaces:** nothing. The publication package registers no coordinator; a shell that includes
  `WorkflowsPublishing` and no feature that registers one is refused when it starts (Publishing's `ActivationCoordinatorCompositionValidator`).

### `IWorkflowTriggerBindingExtractor` *(Core contract — `Elsa.Workflows.Runtime.Core`; engine implementation here)*
- **Kind:** Replacement (one extractor derives trigger bindings from a published executable).
- **Implementation:** `EngineTriggerBindingExtractor`, internal, a singleton as the default is: it is stateless. It reports no
  trigger bindings, since the engine serves routes and schedules itself, so the publication preflight checks only the slot.
- **Replaces:** `WorkflowTriggerBindingExtractor`, through the feature only.

## Consumed contributions

### `IRuntimeDurableValueStorageDriver` *(Core contract — `Elsa.Workflows.Runtime.Core`; registry in `Elsa.Workflows.Runtime.Publications`)*
- **Kind:** Fan-in by key. Each driver keeps the values of the variables, inputs and outputs that name its `DriverKey`.
- **Signature:** `DriverKey`, `Stores(typeAlias)`, `EncodeAsync(value, context)`, `DecodeAsync(encoding, context)`.
- **Built in:** `elsa.json`, the run's own state, is the default. `elsa.memory` is a key the runtime owns, not a driver:
  the running process keeps the value until the workflow waits.
- **Depends on it:** publication refuses a member whose driver the host has not registered; `NativeExecutableMapper` refuses such an
  executable that another host published; `HostValueStorage` gives the engine the drivers; `EngineRunInspection` decodes for the run details.
- **Extend:** `services.AddSingleton<IRuntimeDurableValueStorageDriver, MyDriver>()` on every host. Two drivers under one
  key fail the start. The [migration guide](../../../docs/migration/elsa3-storage-drivers.md#port-a-custom-driver) has an example.

### `IWorkflowActivationStrategy` *(Core contract — `Elsa.Workflows.Runtime.Core`; built-ins here)*
- **Kind:** Fan-in by alias. A workflow names one strategy in `strategyOptions.activationStrategyType`; without one, every start runs.
- **Signature:** `Alias`, `DisplayName`, `Description`, `RequiresCorrelationId`, `GetExclusiveKey(context)`.
- **Built in:** `Singleton`, `CorrelatedSingleton`, `Correlation`.
- **Depends on it:** `EngineActivationCoordinator` refuses to publish a workflow whose strategy cannot hold (`activation-strategy-unsupported`)
  and to serve one whose strategy the host does not have; a start through the Execute API, an HTTP request, a schedule, an event or
  a standalone trigger gives the key to the engine, which claims it in the transaction that creates the run. A run that another
  workflow started claims its key before its first step (`EngineShellRuntime`), and ends as faulted when it cannot.
  `GET runtime/workflows/activation-strategies` lists the host's strategies for Studio.
- **Extend:** `services.AddSingleton<IWorkflowActivationStrategy, MyStrategy>()` on every host, or
  `AddElsa(elsa => elsa.AddActivationStrategy<MyStrategy>())` in an app that embeds Elsa. Two strategies under one alias
  fail the start. The [guide](../../../website/docs/essentials/activation-strategies.md#write-your-own-strategy) has an example.

## Consumed replacement contracts

### `IJobDispatcher` *(Core contract — `Elsa.Workflows.Runtime.Core`; no default)*
- **Kind:** Replacement, optional. Without one, `WorkflowsEngineHosting` runs the background jobs that it takes.
- **Signature:** `DispatchAsync(delivery, cancellationToken)`. The scheduler passes `delivery.Reference` to `IJobRunner.RunAsync`,
  which the same feature registers.
- **Extend:** `services.AddSingleton<IJobDispatcher, MyDispatcher>()`. A second registration fails the start. See
  [another scheduler](../../../docs/architecture/job-workers.md#another-scheduler).

## Registered replacement contracts

### `IRuntimeSecretMask` *(Core contract — `Elsa.Workflows.Runtime.Core`; default in `Elsa.Workflows.Runtime.Publications`)*
- **Kind:** Replacement, declared by `RuntimeSecretMaskReplacementContractAttribute` (one mask per container).
- **Signature:** `Register(activityExecutionId, referenceName, value)`, `HasRegistrations(activityExecutionId)`,
  `Mask(activityExecutionId, text)`, `Release(activityExecutionId)`; the engine runner passes the invocation as the id.
- **Implementation:** `WorkflowsEngineHosting` registers the scoped `DefaultRuntimeSecretMask` with
  `TryAdd`, so a host's own mask registered first is kept. Its `PostConfigureServices` fails composition with
  `MultipleRuntimeSecretMasksException`, naming each, when more than one is registered (constitution 2.6.2).
- **Depends on it:** `RegisteredLeafInvocation`, which resolves it from each run's scope, registers each credential secret it
  resolves under the invocation (spec 1263), masks the fault it records with what it and the activity registered, and
  releases the values (#6396); and `HttpConnectionApplicator`, which
  registers a connection's revealed credentials with it.
- **Override:** register your own mask before the feature, or `services.Replace(...)` it after. A protected HTTP job on
  the engine does not resolve it: `EngineShellRuntime` masks that job's values with its own `DefaultRuntimeSecretMask`.

### `IUnfinishedWorkflowRunReader` *(Core contract — `Elsa.Workflows.Runtime.Core`; implemented by `Elsa.Workflows.Engine.Hosting`)*
- **Kind:** Replacement. Lists the runs of a workflow that have not ended, with the executable and version each started from.
- **Implementation:** `EngineUnfinishedWorkflowRunReader`, scoped. It refuses a tenant whose runs this host does not hold,
  because an empty answer would say that nothing runs. The built-in SQLite and server stores first check
  admitted starts whose first turn has not committed. The ordinary run list and instance detail still show only
  committed runs. A replacement reader must cover accepted starts as well as committed runs.
- **Depends on it:** Publishing's `WorkflowVersionDeletionGuard`, which keeps a version that an unfinished run started from.

## Selected providers

### `IEngineStoreProvider` *(Contract — `Elsa.Workflows.Engine`, namespace `Elsa.Workflows.Engine.Actors`; selected by `Elsa.Workflows.Engine.Hosting`)*
- **Kind:** Named provider. A shell can register several and uses exactly one, chosen by the hosting feature's `Provider` setting.
- **Signature:** `Name`, `Create(EngineStoreHost)`, which returns an `IEngineStore`. A store that can also write in the
  Runtime store's transaction returns an `ITransactionSharingEngineStore`. The store applies `EngineStoreHost.TenantRequestsPerSecond`
  once for the host, over all its owners.
- **Implementations:** `SqliteEngineStoreProvider` and `ServerEngineStoreProvider`, which serves PostgreSQL, SQL Server and MySQL. The
  hosting feature creates them itself from its `SqlitePath` and `ConnectionString` settings.
- **Add one:** register an instance from your own shell feature with
  `services.AddSingleton<IEngineStoreProvider>(new MyProvider(...))`, and set `Provider` to its name. The feature order does not
  matter: the host selects it in `PostConfigureServices`. The provider brings its own settings and prepares its own schema. The host's
  EF migration policy (apply or validate) reaches only the built-in providers; yours needs a setting of its own.
- **Refusals:** a name that nobody registered, a name that is registered twice, a built-in name, and a registration that is not an instance
  fail composition. `AtomicAdmission: true` is refused for a store that cannot share a transaction.
- **Limit:** a package outside this repository can wrap a built-in provider, as the host tests do, but cannot write one from
  scratch: the owner that runs actors attaches to `InlineRootRequests` through the engine's internal store contract. Until
  [ADR 0102](../../../docs/adr/0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md) is complete, a new
  kind of database needs changes in this repository too.

### `IWorkloadClassifier` *(Contract: `Elsa.Workflows.Engine.Core`, namespace `Elsa.Workflows.Engine.Core.WorkloadClasses`; registered by `Elsa.Workflows.Engine.Hosting`)*
- **Kind:** Replacement. A host has one, and asks it only when it has `WorkloadClasses`.
- **Signature:** `Classify(WorkloadStart)`, which returns the name of a class, or null for ordinary work.
- **Default:** `ConfiguredWorkloadClassifier`, internal, which follows the `Workflows` and `Sources` of the host's classes.
- **Replace it:** register a singleton from your own shell feature. The hosting feature adds its default in `PostConfigureServices`, and only
  when there is none. More than one registration fails composition, naming each.
- **Guide:** [Workload classes](../../../docs/workload-classes.md#decide-in-code).

## Registered scoped state

### `WorkflowConnectionAdmission` *(Core model — `Elsa.Workflows.Runtime.Core.Models`; registered by `Elsa.Workflows.Engine.Hosting`)*
- **Kind:** scoped value, one per run scope, open by default. `WorkflowsEngineHosting` registers it with
  `TryAdd`; `RegisteredLeafInvocation` closes it before it creates the activity when the run was admitted under neither the
  shell's tenant nor the shell's own Test Run namespace (spec 1261): a direct Test Run belongs to the shell's tenant.
- **Depends on it:** every `IHttpConnectionApplicator` that resolves connections (today `HttpConnectionApplicator`), which
  refuses every connection when it is closed (#6396). Every run scope has the shell's partition, so this is what keeps
  the host tenant's connections out of a run of another tenant.
- **Refusal (spec 1260):** every refusal for a closed admission carries `WorkflowConnectionAdmission.NotAdmittedCode`
  (`ConnectionNotAdmitted`) and `NotAdmittedMessage(subject)`. An applicator throws an exception that reports the code
  through `IRuntimeFaultClassification.FailureCode` (`ConnectionUnavailableException` with
  `ConnectionFaultCodes.NotAdmitted`); `RegisteredLeafInvocation` records such an exception, in a run whose admission it
  closed, as a fault with that code and the exception's masked message. Any other exception is recorded as before.

## Host-composed state and seams consumed

- `EngineServing` is an internal host singleton, not a contract: the Native `WorkflowRegistry`, the serving set, and the
  `HttpRoutes` and `NativeSchedules` built over it. The engine's hosting passes `ServedWorkflow` as
  `NativeExecutionOptions.ServedWorkflow`, and `NativeExecutableMapper.MapForRun` on the stored executable with its installed activity registry as
  `NativeExecutionOptions.ResolveWorkflow`, so an instance started on a version no slot serves after a restart still runs.
- Schedules are not a contract a host supplies. When the host's `EngineHostCapabilities` say `Schedules`, the switch
  reserves each schedule key in the activation transaction, the coordinator verifies exact active claim bindings
  before it serves a schedule, and the host's schedule owner applies the controls that transaction committed. Provider
  occurrence fencing is tracked in [#5774](https://github.com/elsa-workflows/elsa-foundation/issues/5774). Without
  `Schedules`, a Timer or Cron is refused where it is mapped.
- `EngineHostCapabilities` describes what the foundation runs, including schedules, timers, child workflows, self-sends,
  and whether its HTTP edge serves wait routes. The coordinator maps with it, so a node that needs more is refused
  as `definition_unsupported`.
- A registered leaf runs from the activity registry factory bound when its executable is mapped. The engine invokes
  the bound leaf within the shell scope ([mapping rules](../../../docs/architecture/definitions-on-the-engine.md#mapping-rules)).
- Installed composites (spec 1265) are the activity registry's registrations of public-contract
  `Elsa.Activities.CompositeActivity` classes. `EngineActivityRegistry` keeps them available, the mapper maps them to
  `Native.HostedComposite`, and `InstalledComposites`, which the in-process host passes as
  `NativeExecutionOptions.HostedComposites` (`INativeHostedComposites`), creates and calls the class for each callback.
  It is no extension point of its own: a module contributes a composite with `AddActivity<T>()`.
- `IRuntimeSecretMask` *(replacement contract, `Elsa.Workflows.Runtime.Core`)*: `RegisteredLeafInvocation` resolves it from the
  scope of each run. An activity registers what it reveals from a secret (a connection's credentials, #6396) under its
  invocation; `RegisteredLeafInvocation` masks the fault message it records with it (a returned fault, or an exception thrown
  while the activity runs, while it is disposed, or while the in-process host disposes its run scope) and releases the
  values when the activation ends. Only that fault text is masked: a warning the activity raises, its console output,
  its results and its logs are not. The in-process host passes `appliesConnections` only for a run whose
  `NativeHostedCall.Tenant` is the shell's tenant or the shell's own Test Run namespace (spec 1261); otherwise the runner closes the scope's `WorkflowConnectionAdmission`
  (registered scoped by the in-process hosting feature), which a connection applicator refuses on, and an activity whose
  connection input is bound faults with `ConnectionNotAdmitted` (spec 1260) before it runs. Its registration is described
  under [Registered replacement contracts](#registered-replacement-contracts).
- `IRuntimeSecretResolver` *(replacement contract, `Elsa.Workflows.Runtime.Core`; implemented by the Secrets bridge)*:
  `RegisteredLeafInvocation` resolves it from the scope of each run to read a credential input's secret each time the activity
  runs (spec 1263), under the tenant the in-process host passes as `secretTenant` (the one whose connections the run
  gets). A shell without one, or without a mask, faults such a step with `hosted.secret-unavailable`.
- The coordinator notifies the shell's `IWorkflowTriggerIndexObserver` set (Studio's workflow library among them) when
  what a definition serves changes.

## Recorded values

An actor type that records values implements `IActorContributions` from [`Elsa.Actors.Core`](../../../foundation/Actors/src/Core/EXTENSION_POINTS.md).
Declare each supported type once in `IReadOnlyList<Type> ContributionTypes`. The composed provider accepts
`ActorValueRecord`, `WorkflowOutputProjection` or both. `WorkflowActor` declares both.
An `IActorType` decorator around it must implement the same interface and forward the declaration
to the wrapped actor. The SQLite and server hosts check declarations on both actors when creating the owner.
The engine store also checks that the primary actor and inline starts use its configured actor key and that
the optional schedule actor uses the configured schedule key. Reserve a distinct schedule key even when no
schedule actor runs because job dispatch still uses it. The schedule role has no workflow contribution bindings.

For a declaring actor, the current `IActorTurn` also implements `IActorContributionSink`. The built-in
`ActorAdapter` supplies this object per invocation. A custom host must do the same. `WorkflowActor` requires
the sink even for commands and forwards `ITurn.RecordValue` to `void Add<T>(T data) where T : notnull`.
Only the exact declared type is accepted. A retained sink cannot be used after return, cancellation or failure.
The EF providers and the [in-memory reference store](../Elsa.Workflows.Engine/README.md#cross-domain-contributions)
stage values and named outputs with the checkpoint. A recorded value requires a write. A named output only
accompanies an otherwise durable successful completion. The workflow retains every name and only the permitted
values. An unsupported replacement omits the body. The caller and parent receive the full result.
The reference store keeps immutable copies for conformance checks. It does
not expose the optional read and audit contract described below. Ordinary actors need neither interface. See the [foundation contract](../../../docs/architecture/foundation-contract.md#optional-turn-contributions).

A store that implements the optional `IActorRecordedValues` contract keeps the inputs, outputs and variable changes that a turn
records ([ADR 0100](../../../docs/adr/0100-a-run-records-the-values-of-its-steps-when-asked.md)): it lists them for one
activity execution, reads one payload with an audit record, and erases and expires payloads. The shipped SQLite and
PostgreSQL profiles implement it. The engine API checks the resource permissions before it calls it.

## Committed state for inspection

The optional `IActorCommittedStateReads` foundation read (spec 1266) returns one actor's committed state at its last
commit. The shipped SQLite and PostgreSQL profiles implement it; an isolated scope reads only an isolated Test Run root
and an ordinary scope only an ordinary root. `EngineRuns.ReadCommittedStateAsync` calls it when the host's reads
offer it and returns nothing otherwise. Engine run inspection uses it to show a run's current workflow variable values;
the retained API applies the sensitive-inspect permission to them, as it does to outputs. The registered User Tasks
module reads its tracked waits through `IWorkflowWaits` and uses the exact resumed event receipt to settle the durable
task journal.
