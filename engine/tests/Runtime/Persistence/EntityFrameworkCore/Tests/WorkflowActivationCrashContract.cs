using Microsoft.Extensions.DependencyInjection;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Core.Configuration;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Recovery;
using Elsa.Workflows.Runtime.Services.Triggers;
using Elsa.Workflows.Runtime.Tests.Fixtures;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

/// <summary>
/// Where an activation can stop, and concurrent activations of the same artifact (#2251), now that a slot and its serving
/// projections switch in one commit (#2230). Each process runs the engine's coordinator. Written once and run against
/// the in-memory stores and EF Core on SQLite (<c>WorkflowActivationCrashContractTests</c>) and on PostgreSQL, SQL
/// Server and MySQL (the provider tests).
/// </summary>
/// <remarks>
/// A process that stops for good once its switch commits is <see cref="PauseAfterSwitch"/> with nothing to resume it; one
/// that stops before is a switch held at a <see cref="Latch"/> that is never released. Each scenario then works through
/// another process over the same durable state and checks what serves, through each activation's state in the two
/// projection stores and the rows of its trigger-binding projection. The property every scenario holds them to: the slot
/// names the activation that serves, it alone serves, its rows follow it, its reference is live, and every activation it
/// replaced is switched off and retired. The engine prepares no recurring-schedule rows for an activation, so the
/// schedule store is held to its state alone; <see cref="ProjectionSwitchContract"/> holds its rows to the switch.
/// </remarks>
internal static partial class WorkflowActivationCrashContract
{
    private const string DefinitionId = "definition-crash";
    private const string SlotName = "default";
    private const string NodeId = "node-start";
    private const string RowName = "crash-contract-row";
    internal static readonly DateTimeOffset Now = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static readonly string SlotId = WorkflowActivationSlotIdentity.Create(DefinitionId, SlotName);

    /// <summary>Every activation a scenario makes, in ordinal order: each projection store is asked about each.</summary>
    private static readonly string[] Activations = ["activation-1", "activation-2", "activation-3"];

    private static readonly Dictionary<string, Func<Func<ActivationStores>, Task>> Crashes = new()
    {
        ["a-call-that-stops-after-its-switch-leaves-the-activation-whole"] = ACallThatStopsAfterItsSwitchLeavesTheActivationWholeAsync,
        ["a-call-that-stops-before-its-switch-leaves-the-predecessor-serving"] = ACallThatStopsBeforeItsSwitchLeavesThePredecessorServingAsync,
        ["a-switch-whose-projection-cannot-switch-moves-nothing"] = ASwitchWhoseProjectionCannotSwitchMovesNothingAsync,
        ["a-call-cancelled-before-its-sequence-writes-nothing"] = ACallCancelledBeforeItsSequenceWritesNothingAsync,
        ["a-refused-switch-changes-nothing"] = ARefusedSwitchChangesNothingAsync,
        ["a-stale-call-cannot-switch-a-replaced-first-activation-back-on"] = AStaleCallCannotSwitchAReplacedFirstActivationBackOnAsync,
        ["a-revert-restores-the-predecessor-with-a-live-reference"] = ARevertRestoresThePredecessorWithALiveReferenceAsync,
        ["a-slot-remembers-the-activation-unpublished-last-and-not-one-that-failed"] = ASlotRemembersTheActivationUnpublishedLastAsync,
        ["a-revert-refused-after-a-later-writer-moved-the-slot-changes-nothing"] = ARevertRefusedAfterALaterWriterMovedTheSlotChangesNothingAsync,
        ["in-flight-activation-and-a-concurrent-check-that-it-serves-agree"] = InFlightActivationAndAConcurrentCheckThatItServesAgreeAsync,
        ["a-slot-whose-activation-does-not-serve-is-reported-not-built-on"] = ASlotWhoseActivationDoesNotServeIsReportedNotBuiltOnAsync,
        ["deactivating-a-slot-whose-activation-does-not-serve-clears-it"] = DeactivatingASlotWhoseActivationDoesNotServeClearsItAsync,
        ["projection-switch-is-a-no-op-once-made"] = ProjectionSwitchIsANoOpOnceMadeAsync,
        ["projection-switch-is-refused-once-the-replaced-activation-is-off"] = ProjectionSwitchIsRefusedOnceTheReplacedActivationIsOffAsync
    };

    // Built on first use: the partial files' static fields initialize in an order the compiler does not promise.
    private static readonly Lazy<Dictionary<string, Func<Func<ActivationStores>, Task>>> AllScenarios = new(() =>
        Crashes.Concat(ConcurrentCalls).ToDictionary(scenario => scenario.Key, scenario => scenario.Value));

    private static Dictionary<string, Func<Func<ActivationStores>, Task>> All => AllScenarios.Value;

    public static TheoryData<string> Scenarios => ToTheoryData(All.Keys);

    public static Task RunAsync(string scenario, Func<ActivationStores> open) => All[scenario](open);

    private static TheoryData<string> ToTheoryData(IEnumerable<string> scenarios)
    {
        var data = new TheoryData<string>();
        foreach (var scenario in scenarios)
            data.Add(scenario);
        return data;
    }

    /// <summary>
    /// A process that stops once its switch commits leaves the slot, the projections and the references agreeing. A
    /// check that the slot serves finds it already active and makes the checking process serve it; activating the same
    /// artifact again finds it already active too.
    /// </summary>
    private static async Task ACallThatStopsAfterItsSwitchLeavesTheActivationWholeAsync(Func<ActivationStores> open)
    {
        await ActivateAsync(open, "activation-1", "artifact-1");
        await StopAfterSwitchAsync(open, "activation-2", "artifact-2");
        await using var node = Start(open());

        await node.AssertConsistentAsync("activation-2", "activation-1");
        Assert.Null(node.HostServing);
        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, (await node.Coordinator.EnsureServingAsync(DefinitionId, SlotName)).Outcome);
        Assert.Equal("activation-2", node.HostServing);
        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, (await node.ActivateAsync("activation-2", "artifact-2")).Outcome);
        await node.AssertConsistentAsync("activation-2", "activation-1");
    }

    /// <summary>
    /// A process that stops before its switch leaves the activation it would have replaced serving, untouched, and its own
    /// projection prepared, never serving. The next activation replaces the predecessor cleanly and leaves it alone.
    /// </summary>
    private static async Task ACallThatStopsBeforeItsSwitchLeavesThePredecessorServingAsync(Func<ActivationStores> open)
    {
        await ActivateAsync(open, "activation-1", "artifact-1");
        await StopBeforeSwitchAsync(open, "activation-2", "artifact-2");
        await using var node = Start(open());
        await node.AssertConsistentAsync("activation-1");
        await node.AssertProjectionsAsync("activation-2", WorkflowActivationProjectionState.Prepared);

        Assert.Equal(WorkflowActivationOutcome.Activated, (await node.ActivateAsync("activation-3", "artifact-3")).Outcome);

        await node.AssertConsistentAsync("activation-3", "activation-1");
        await node.AssertProjectionsAsync("activation-2", WorkflowActivationProjectionState.Prepared);
    }

    /// <summary>
    /// A call is cancelled while it waits to start its sequence, as a node shutting down mid-reconcile is. The
    /// cancellation is rethrown, not reported as a lease that could not be acquired, and the call has written nothing.
    /// </summary>
    private static async Task ACallCancelledBeforeItsSequenceWritesNothingAsync(Func<ActivationStores> open)
    {
        await ActivateAsync(open, "activation-1", "artifact-1");
        using var cancellation = new CancellationTokenSource();
        var latch = new Latch();
        await using var node = Start(open(), beforeSequence: latch.PassAsync);
        var call = node.ActivateAsync("activation-2", "artifact-2", cancellation.Token);
        Assert.Same(latch.Reached, await Task.WhenAny(call, latch.Reached));

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await node.AssertConsistentAsync("activation-1");
        await node.AssertProjectionsAsync("activation-2", WorkflowActivationProjectionState.Missing);
        Assert.Null(await node.Stores.References.FindAsync(WorkflowActivationReferenceIdentity.Create("activation-2")));
    }

    /// <summary>
    /// The direction that would look like success: a switch whose recurring schedules were never prepared. The slot must not
    /// move while a projection cannot switch, or it would name an activation that serves only in part. Nothing moves, the
    /// call fails, and the predecessor keeps serving.
    /// </summary>
    private static async Task ASwitchWhoseProjectionCannotSwitchMovesNothingAsync(Func<ActivationStores> open)
    {
        await ActivateAsync(open, "activation-1", "artifact-1");
        await using var node = Start(open());
        var slot = await node.Stores.Authority.FindAsync(DefinitionId, SlotName);
        await node.PrepareCandidateAsync("activation-2", "artifact-2", schedules: false);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await node.Stores.Switch.TryActivateAsync(
            new(DefinitionId, SlotName, "activation-2", WorkflowActivationSource.Publishing, slot!.Revision, Now)));

        Assert.Equal(slot, await node.Stores.Authority.FindAsync(DefinitionId, SlotName));
        await node.AssertConsistentAsync("activation-1");
        Assert.Equal(WorkflowActivationProjectionState.Prepared, await node.Stores.Bindings.FindActivationStateAsync("activation-2"));
    }

    /// <summary>
    /// A switch at a revision the slot has moved past is refused, and leaves everything as it found it: the slot, the
    /// candidate's prepared projection, and its reference, which a discard had retired as failed and which a switch that
    /// committed would have resumed.
    /// </summary>
    private static async Task ARefusedSwitchChangesNothingAsync(Func<ActivationStores> open)
    {
        await ActivateAsync(open, "activation-1", "artifact-1");
        await using var node = Start(open());
        var slot = await node.Stores.Authority.FindAsync(DefinitionId, SlotName);
        await node.PrepareCandidateAsync("activation-2", "artifact-2");
        await node.Stores.References.RetireAsync(WorkflowActivationReferenceIdentity.Create("activation-2"), Now, WorkflowActivationSwitchRules.NotServingRetireReason);

        var refusal = await node.Stores.Switch.TryActivateAsync(new(DefinitionId, SlotName, "activation-2", WorkflowActivationSource.Publishing, slot!.Revision - 1, Now));

        Assert.Equal((false, WorkflowActivationConflict.RevisionMismatch), (refusal.Succeeded, refusal.Conflict));
        Assert.Equal(slot, await node.Stores.Authority.FindAsync(DefinitionId, SlotName));
        await node.AssertConsistentAsync("activation-1");
        await node.AssertProjectionsAsync("activation-2", WorkflowActivationProjectionState.Prepared);
        Assert.Equal(WorkflowActivationSwitchRules.NotServingRetireReason, (await node.FindReferenceAsync("activation-2")).DeletedReason);
    }

    /// <summary>
    /// A call reads the slot before another process activates the same first activation and then replaces it. Nothing
    /// switches projections without moving the slot from the revision it read, so the stale call is refused, switches
    /// nothing, and only the successor serves.
    /// </summary>
    private static async Task AStaleCallCannotSwitchAReplacedFirstActivationBackOnAsync(Func<ActivationStores> open)
    {
        await using var race = await StartRaceAsync(open, "activation-1", "artifact-1");
        await ActivateAsync(open, "activation-1", "artifact-1");
        await ActivateAsync(open, "activation-2", "artifact-2");

        var result = await race.ReleaseAsync();

        Assert.Equal(WorkflowActivationOutcome.Conflict, result.Outcome);
        Assert.Equal("activation-2", result.Slot.ActiveActivationId);
        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, (await race.Loser.Coordinator.EnsureServingAsync(DefinitionId, SlotName)).Outcome);
        await race.Loser.AssertServingAsync("activation-2");
        Assert.Equal("activation-2", await race.Loser.SlotActivationAsync());
        await race.Loser.AssertRetiredAsync("activation-1");
    }

    /// <summary>
    /// An activation fails after its switch, while another process checks that the slot serves meanwhile. The check writes
    /// nothing, and the revert restores the predecessor's reference in the commit that switches it back on, so the
    /// predecessor never serves with a retired reference.
    /// </summary>
    private static async Task ARevertRestoresThePredecessorWithALiveReferenceAsync(Func<ActivationStores> open)
    {
        await ActivateAsync(open, "activation-1", "artifact-1");
        var resume = new TaskCompletionSource();
        var stores = open();
        var pause = new PauseAfterSwitch(stores.Switch, resume.Task);
        await using var inFlight = Start(stores with { Switch = pause }, observer: new FailOnceObserver());
        var activation = inFlight.ActivateAsync("activation-2", "artifact-2");
        Assert.Same(pause.Paused, await Task.WhenAny(activation, pause.Paused));
        await using var other = Start(open());
        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, (await other.Coordinator.EnsureServingAsync(DefinitionId, SlotName)).Outcome);
        await other.AssertConsistentAsync("activation-2", "activation-1");

        resume.SetResult();
        var result = await activation;

        Assert.Equal(WorkflowActivationStep.TriggerObserverNotification, result.FailedStep);
        Assert.Null(result.CompensationDiagnostic);
        await other.AssertConsistentAsync("activation-1");
        await other.AssertProjectionsAsync("activation-2", WorkflowActivationProjectionState.Missing);
        Assert.Equal(WorkflowActivationSwitchRules.NotServingRetireReason, (await other.FindReferenceAsync("activation-2")).DeletedReason);
    }

    /// <summary>A restore needs it, also after a later activation of the empty slot failed.</summary>
    private static async Task ASlotRemembersTheActivationUnpublishedLastAsync(Func<ActivationStores> open)
    {
        await ActivateAsync(open, "activation-1", "artifact-1");
        await using (var node = Start(open()))
            Assert.True((await node.DeactivateAsync("artifact-1")).Succeeded);
        await using var failing = Start(open(), observer: new FailOnceObserver());

        Assert.Equal(WorkflowActivationStep.TriggerObserverNotification, (await failing.ActivateAsync("activation-2", "artifact-2")).FailedStep);

        var slot = (await open().Authority.FindAsync(DefinitionId, SlotName))!;
        Assert.Equal((null, "activation-1"), (slot.ActiveActivationId, slot.UnpublishedActivationId));
    }

    /// <summary>
    /// A revert undoes only its caller's own transition, and only while the slot stands where that transition left it. An
    /// activation fails after its switch, once another node has activated a later artifact in the slot. Its revert is
    /// refused and changes nothing: the slot, and the projections and references of all three activations, stay as the
    /// later activation left them, and the call reports that its compensation failed.
    /// </summary>
    private static async Task ARevertRefusedAfterALaterWriterMovedTheSlotChangesNothingAsync(Func<ActivationStores> open)
    {
        await ActivateAsync(open, "activation-1", "artifact-1");
        var resume = new TaskCompletionSource();
        var stores = open();
        var pause = new PauseAfterSwitch(stores.Switch, resume.Task);
        await using var inFlight = Start(stores with { Switch = pause }, observer: new FailOnceObserver());
        var activation = inFlight.ActivateAsync("activation-2", "artifact-2");
        Assert.Same(pause.Paused, await Task.WhenAny(activation, pause.Paused));
        await using var other = Start(open());
        Assert.Equal(WorkflowActivationOutcome.Activated, (await other.ActivateAsync("activation-3", "artifact-3")).Outcome);
        var before = await other.SnapshotAsync("activation-1", "activation-2", "activation-3");

        resume.SetResult();
        var result = await activation;

        Assert.Equal(WorkflowActivationStep.TriggerObserverNotification, result.FailedStep);
        Assert.StartsWith("Authority compensation failed", result.CompensationDiagnostic, StringComparison.Ordinal);
        Assert.Equal(before, await other.SnapshotAsync("activation-1", "activation-2", "activation-3"));
        await other.AssertConsistentAsync("activation-3", "activation-2", "activation-1");
    }

    /// <summary>
    /// An activation still running past its switch, and a check on another node that its slot serves, agree: the check
    /// finds the activation already active and writes nothing, and the activation finishes.
    /// </summary>
    private static async Task InFlightActivationAndAConcurrentCheckThatItServesAgreeAsync(Func<ActivationStores> open)
    {
        await ActivateAsync(open, "activation-1", "artifact-1");
        var resume = new TaskCompletionSource();
        var stores = open();
        var pause = new PauseAfterSwitch(stores.Switch, resume.Task);
        await using var inFlight = Start(stores with { Switch = pause });
        var activation = inFlight.ActivateAsync("activation-2", "artifact-2");
        Assert.Same(pause.Paused, await Task.WhenAny(activation, pause.Paused));
        await using var other = Start(open());

        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, (await other.Coordinator.EnsureServingAsync(DefinitionId, SlotName)).Outcome);
        resume.SetResult();

        Assert.Equal(WorkflowActivationOutcome.Activated, (await activation).Outcome);
        await other.AssertConsistentAsync("activation-2", "activation-1");
    }

    /// <summary>
    /// The direction that would look like success: a slot that names an activation whose projection is not switched on,
    /// which only a fault or a manual change leaves. Nothing builds on it or reports it active: activating the same
    /// artifact, replacing it, and checking that it serves all fail naming the remedy, and nothing is switched.
    /// </summary>
    private static async Task ASlotWhoseActivationDoesNotServeIsReportedNotBuiltOnAsync(Func<ActivationStores> open)
    {
        await ActivateAsync(open, "activation-1", "artifact-1");
        await using var node = Start(open());
        await node.NameUnswitchedActivationAsync("activation-2", "artifact-2");

        WorkflowActivationResult[] results =
        [
            await node.ActivateAsync("activation-2", "artifact-2"),
            await node.ActivateAsync("activation-3", "artifact-3"),
            await node.Coordinator.EnsureServingAsync(DefinitionId, SlotName)
        ];

        Assert.All(results, result =>
        {
            Assert.Equal(WorkflowActivationOutcome.Failed, result.Outcome);
            Assert.Contains("Unpublish the slot", result.Diagnostic, StringComparison.Ordinal);
        });
        Assert.Equal("activation-2", await node.SlotActivationAsync());
        await node.AssertServingAsync("activation-1");
        await node.AssertProjectionsAsync("activation-2", WorkflowActivationProjectionState.Prepared);
        await node.AssertProjectionsAsync("activation-3", WorkflowActivationProjectionState.Missing);
    }

    /// <summary>
    /// The remedy that failure names works: unpublishing a slot whose activation does not serve empties the slot and
    /// deletes that activation's projections, and the next activation of the slot is a clean one.
    /// </summary>
    private static async Task DeactivatingASlotWhoseActivationDoesNotServeClearsItAsync(Func<ActivationStores> open)
    {
        await using var node = Start(open());
        await node.NameUnswitchedActivationAsync("activation-1", "artifact-1");

        var result = await node.DeactivateAsync("artifact-1");

        Assert.Equal(WorkflowActivationOutcome.Deactivated, result.Outcome);
        await node.AssertNothingServesAsync("activation-1");
        Assert.Equal(WorkflowActivationOutcome.Activated, (await node.ActivateAsync("activation-2", "artifact-2")).Outcome);
        await node.AssertConsistentAsync("activation-2");
    }

    /// <summary>
    /// Every projection store reports an activation's lifecycle, and switching an activation on that already serves, with
    /// its replaced activation already off, is a no-op success.
    /// </summary>
    private static async Task ProjectionSwitchIsANoOpOnceMadeAsync(Func<ActivationStores> open)
    {
        await using var node = Start(open());
        await node.AssertProjectionsAsync("activation-1", WorkflowActivationProjectionState.Missing);
        await node.PrepareCandidateAsync("activation-1", "artifact-1");
        await node.AssertProjectionsAsync("activation-1", WorkflowActivationProjectionState.Prepared);
        await node.SwitchAsync("activation-1", null);
        await node.PrepareCandidateAsync("activation-2", "artifact-2");

        for (var attempt = 0; attempt < 2; attempt++)
            await node.SwitchAsync("activation-2", "activation-1");

        await node.AssertProjectionsAsync("activation-2", WorkflowActivationProjectionState.Active);
        await node.AssertProjectionsAsync("activation-1", WorkflowActivationProjectionState.Replaced);
        await node.AssertServingAsync("activation-2");
    }

    /// <summary>
    /// Every projection store, the in-memory ones included, refuses to switch on a candidate whose replaced activation no
    /// longer serves, and a candidate that serves beside its replaced activation. Nothing changes on a refusal.
    /// </summary>
    private static async Task ProjectionSwitchIsRefusedOnceTheReplacedActivationIsOffAsync(Func<ActivationStores> open)
    {
        await using var node = Start(open());
        await node.PrepareCandidateAsync("activation-1", "artifact-1");
        await node.SwitchAsync("activation-1", null);
        await node.PrepareCandidateAsync("activation-2", "artifact-2");
        await node.SwitchAsync("activation-2", "activation-1");
        await node.PrepareCandidateAsync("activation-3", "artifact-3");

        await node.AssertSwitchRefusedAsync("activation-3", "activation-1");
        await node.AssertSwitchRefusedAsync("activation-3", "activation-missing");
        await node.SwitchAsync("activation-3", null);
        await node.AssertSwitchRefusedAsync("activation-3", "activation-2");

        await node.AssertProjectionsAsync("activation-1", WorkflowActivationProjectionState.Replaced);
        await node.AssertServingAsync("activation-2", "activation-3");
    }

    private static ActivationNode Start(
        ActivationStores stores,
        IWorkflowTriggerIndexObserver? observer = null,
        Func<Task>? beforeSequence = null) =>
        new(stores, observer, beforeSequence);

    private static async Task ActivateAsync(Func<ActivationStores> open, string activationId, string artifactId)
    {
        await using var node = Start(open());
        Assert.Equal(WorkflowActivationOutcome.Activated, (await node.ActivateAsync(activationId, artifactId)).Outcome);
    }

    /// <summary>Runs an activation in a process that stops for good once its switch commits.</summary>
    private static async Task StopAfterSwitchAsync(Func<ActivationStores> open, string activationId, string artifactId)
    {
        var stores = open();
        var pause = new PauseAfterSwitch(stores.Switch);
        await using var node = Start(stores with { Switch = pause });

        var activation = node.ActivateAsync(activationId, artifactId);

        Assert.Same(pause.Paused, await Task.WhenAny(activation, pause.Paused));
    }

    /// <summary>Runs an activation in a process that stops for good just before its switch: it has minted and prepared.</summary>
    private static async Task StopBeforeSwitchAsync(Func<ActivationStores> open, string activationId, string artifactId)
    {
        var latch = new Latch();
        var stores = open();
        await using var node = Start(stores with { Switch = new InterceptedSwitch(stores.Switch) { BeforeActivate = latch.PassAsync } });

        var activation = node.ActivateAsync(activationId, artifactId);

        Assert.Same(latch.Reached, await Task.WhenAny(activation, latch.Reached));
    }

    /// <summary>
    /// A workflow the engine maps. The engine prepares an empty projection for it; the row every activation carries here
    /// comes from <see cref="Row"/>.
    /// </summary>
    private static WorkflowExecutable Executable(string artifactId) => RuntimeEventExecutableTestFixture.Create(
        new WorkflowExecutableIdentity(artifactId, DefinitionId, "version-1", "1.0.0", $"sha256:{artifactId}"), NodeId, "crash-contract", Now);

    /// <summary>
    /// The one row of an activation's trigger-binding projection, so that every scenario also holds the stores to moving
    /// an activation's rows with its state. A host writes such rows for workflows that start on a schedule or an event,
    /// and those claims have contracts of their own; this row reserves nothing and no stimulus routes to it. Its artifact
    /// is a name of its own, because a preparation carries the activation and not its artifact.
    /// </summary>
    private static WorkflowTriggerBinding Row(string activationId) => new(
        WorkflowTriggerBinding.BuildId(activationId, RowName, NodeId, RowName),
        RowName,
        DefinitionId,
        "1.0.0",
        $"sha256:{RowName}",
        NodeId,
        RowName,
        RowName,
        null,
        new Dictionary<string, string>(),
        Now,
        activationId,
        SlotId);

    private static WorkflowExecutableSourceReference Reference(string artifactId) => new(
        SourceReferenceId: "caller-reference",
        ArtifactId: artifactId,
        SourceKind: "workflow-definition-version",
        SourceId: "version-1",
        SourceVersion: "1.0.0",
        DefinitionId: DefinitionId,
        DefinitionVersionId: "version-1",
        ArtifactVersion: "1.0.0",
        CreatedAt: Now,
        PublishedAt: Now,
        Scope: WorkflowExecutableReferenceScope.Published);

    /// <summary>One process: the engine's coordinator, with what the process serves, over its own view of the durable stores.</summary>
    private sealed class ActivationNode : IAsyncDisposable
    {
        private readonly ProcessBindings _bindings;
        private readonly EngineServing _serving = new();

        public ActivationNode(ActivationStores stores, IWorkflowTriggerIndexObserver? observer, Func<Task>? beforeSequence)
        {
            Stores = stores;
            _bindings = new(stores.Bindings);
            Coordinator = new(
                stores.Authority,
                stores.Switch,
                stores.References,
                new RootWrites(stores, beforeSequence),
                stores.Executables,
                _bindings,
                _serving,
                new FixedTimeProvider(Now),
                stores.Schedules,
                triggerObservers: observer is null ? null : [observer])
            {
                ActivityRegistry = RuntimeEventExecutableTestFixture.InstalledActivities
            };
        }

        public ActivationStores Stores { get; }
        public EngineActivationCoordinator Coordinator { get; }

        /// <summary>The activation this process serves for the slot, which a process learns from its own calls alone.</summary>
        public string? HostServing => _serving.Find(SlotId)?.ActivationId;

        public async Task<WorkflowActivationResult> ActivateAsync(string activationId, string artifactId, CancellationToken cancellationToken = default, string slotName = SlotName)
        {
            var executable = Executable(artifactId);
            await Stores.Executables.SaveAsync(executable, CancellationToken.None);
            return await Coordinator.ActivateAsync(
                new WorkflowActivationCommand(
                    executable,
                    Reference(artifactId),
                    slotName,
                    activationId,
                    WorkflowActivationSource.Publishing,
                    await RevisionAsync(slotName)),
                cancellationToken);
        }

        public async Task<WorkflowActivationResult> DeactivateAsync(string artifactId) =>
            await Coordinator.DeactivateAsync(new WorkflowDeactivationCommand(
                Executable(artifactId),
                SlotName,
                WorkflowActivationSource.Publishing,
                await RevisionAsync()));

        /// <summary>Makes this node's next projection preparation fail before it writes anything.</summary>
        public void FailNextPreparation(Exception failure) => _bindings.NextFailure = failure;

        /// <summary>Holds this node's next projection preparation at <paramref name="latch"/>: the call has minted its reference and prepared nothing.</summary>
        public void HoldNextPreparation(Latch latch) => _bindings.BeforeNext = latch.PassAsync;

        /// <summary>
        /// A candidate made by hand, for the scenarios that drive the stores and the switch themselves: its executable, a
        /// live reference and its prepared projections. Without <paramref name="schedules"/> its recurring schedules are
        /// left unprepared, which no switch accepts.
        /// </summary>
        public async Task PrepareCandidateAsync(string activationId, string artifactId, bool schedules = true)
        {
            await Stores.Executables.SaveAsync(Executable(artifactId));
            await Stores.References.SaveAsync(Reference(artifactId) with
            {
                SourceReferenceId = WorkflowActivationReferenceIdentity.Create(activationId),
                ActivationId = activationId,
                SlotId = SlotId
            });
            await Stores.Bindings.PrepareActivationAsync(activationId, [Row(activationId)]);
            if (schedules)
                await Stores.Schedules.PrepareActivationAsync(activationId, []);
        }

        /// <summary>
        /// A slot that names an activation whose projection is prepared and not switched on, while the one it replaced,
        /// if any, still serves: a state no switch leaves, since it moves the slot and the projections in one commit.
        /// </summary>
        public async Task<WorkflowActivationSlot> NameUnswitchedActivationAsync(string activationId, string artifactId)
        {
            await PrepareCandidateAsync(activationId, artifactId);
            var transition = await Stores.Authority.TryActivateAsync(new(DefinitionId, SlotName, activationId, WorkflowActivationSource.Publishing, await RevisionAsync(), Now));
            Assert.True(transition.Succeeded);
            return transition.Slot;
        }

        /// <summary>Switches one activation's projections on and its replaced activation's off, in each store by itself and without the slot.</summary>
        public async Task SwitchAsync(string activationId, string? replacedActivationId)
        {
            await Stores.SwitchBindings(activationId, replacedActivationId);
            await Stores.SwitchSchedules(activationId, replacedActivationId);
        }

        public async Task AssertSwitchRefusedAsync(string activationId, string replacedActivationId)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await Stores.SwitchBindings(activationId, replacedActivationId));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await Stores.SwitchSchedules(activationId, replacedActivationId));
        }

        public async Task<string?> SlotActivationAsync() =>
            (await Stores.Authority.FindAsync(DefinitionId, SlotName))?.ActiveActivationId;

        /// <summary>
        /// Asserts which activations serve: each store reports exactly these as switched on, and every activation's row
        /// follows its state, so it is on only while its activation serves and gone once its projection is.
        /// </summary>
        public async Task AssertServingAsync(params string[] activationIds)
        {
            var expected = activationIds.Order(StringComparer.Ordinal).ToArray();
            var bound = new List<string>();
            var scheduled = new List<string>();
            foreach (var activationId in Activations)
            {
                var state = await Stores.Bindings.FindActivationStateAsync(activationId);
                if (state == WorkflowActivationProjectionState.Active) bound.Add(activationId);
                if (await Stores.Schedules.FindActivationStateAsync(activationId) == WorkflowActivationProjectionState.Active) scheduled.Add(activationId);

                var rows = await Stores.Bindings.ListByActivationAsync(activationId);
                if (state == WorkflowActivationProjectionState.Missing)
                    Assert.Empty(rows);
                else
                    Assert.Equal(state == WorkflowActivationProjectionState.Active, Assert.Single(rows).IsActive);
            }

            Assert.Equal(expected, bound);
            Assert.Equal(expected, scheduled);
        }

        public async Task AssertRetiredAsync(string activationId) =>
            Assert.Equal(WorkflowActivationSwitchRules.ReplacedRetireReason, (await FindReferenceAsync(activationId)).DeletedReason);

        public async Task AssertLiveAsync(string activationId) => Assert.Null((await FindReferenceAsync(activationId)).DeletedAt);

        /// <summary>Asserts one activation's state in both projection stores.</summary>
        public async Task AssertProjectionsAsync(string activationId, WorkflowActivationProjectionState expected)
        {
            Assert.Equal(expected, await Stores.Bindings.FindActivationStateAsync(activationId));
            Assert.Equal(expected, await Stores.Schedules.FindActivationStateAsync(activationId));
        }

        /// <summary>
        /// Asserts that the slot, the projections and the references agree: the slot names <paramref name="activationId"/>,
        /// it alone serves, its reference is live, and each replaced activation is switched off and retired.
        /// </summary>
        public async Task AssertConsistentAsync(string activationId, params string[] replaced)
        {
            Assert.Equal(activationId, await SlotActivationAsync());
            await AssertServingAsync(activationId);
            await AssertLiveAsync(activationId);
            foreach (var other in replaced)
            {
                await AssertProjectionsAsync(other, WorkflowActivationProjectionState.Replaced);
                await AssertRetiredAsync(other);
            }
        }

        /// <summary>
        /// The slot, and each activation's state in both projection stores and its reference's retirement: what a refused
        /// operation must leave exactly as it was.
        /// </summary>
        public async Task<object?[]> SnapshotAsync(params string[] activationIds)
        {
            var snapshot = new List<object?> { await Stores.Authority.FindAsync(DefinitionId, SlotName) };
            foreach (var activationId in activationIds)
            {
                var reference = await Stores.References.FindAsync(WorkflowActivationReferenceIdentity.Create(activationId));
                snapshot.AddRange(
                [
                    activationId,
                    await Stores.Bindings.FindActivationStateAsync(activationId),
                    await Stores.Schedules.FindActivationStateAsync(activationId),
                    reference is null,
                    reference?.DeletedAt,
                    reference?.DeletedReason
                ]);
            }

            return snapshot.ToArray();
        }

        /// <summary>Asserts that the slot is empty, nothing serves, and each of <paramref name="activationIds"/> has no projection left.</summary>
        public async Task AssertNothingServesAsync(params string[] activationIds)
        {
            Assert.Null(await SlotActivationAsync());
            await AssertServingAsync();
            foreach (var activationId in activationIds)
                await AssertProjectionsAsync(activationId, WorkflowActivationProjectionState.Missing);
        }

        /// <summary>The activation has no projection and its reference is retired as failed: it was discarded.</summary>
        public async Task AssertDiscardedAsync(string activationId)
        {
            await AssertProjectionsAsync(activationId, WorkflowActivationProjectionState.Missing);
            Assert.Equal(WorkflowActivationSwitchRules.NotServingRetireReason, (await FindReferenceAsync(activationId)).DeletedReason);
        }

        public ValueTask DisposeAsync() => Stores.Lifetime?.DisposeAsync() ?? ValueTask.CompletedTask;

        public async Task<WorkflowExecutableSourceReference> FindReferenceAsync(string activationId) =>
            await Stores.References.FindAsync(WorkflowActivationReferenceIdentity.Create(activationId))
            ?? throw new InvalidOperationException($"Activation '{activationId}' has no source reference.");

        private async Task<long> RevisionAsync(string slotName = SlotName) => (await Stores.Authority.FindAsync(DefinitionId, slotName))?.Revision ?? 0;
    }

    /// <summary>
    /// The trigger-binding store of one process. It adds <see cref="Row"/> to each projection the coordinator prepares,
    /// and a scenario can hold or fail the next preparation.
    /// </summary>
    private sealed class ProcessBindings(IWorkflowTriggerBindingStore inner) : ForwardingTriggerBindingStore(inner)
    {
        public Exception? NextFailure { get; set; }

        public Func<Task>? BeforeNext { get; set; }

        public override async ValueTask PrepareActivationAsync(string activationId, IReadOnlyCollection<WorkflowTriggerBinding> bindings, CancellationToken cancellationToken = default)
        {
            if (BeforeNext is { } hold)
            {
                BeforeNext = null;
                await hold();
            }

            if (NextFailure is { } failure)
            {
                NextFailure = null;
                throw failure;
            }

            await base.PrepareActivationAsync(activationId, [.. bindings, Row(activationId)], cancellationToken);
        }
    }

    /// <summary>A trigger observer whose first notification fails, failing the activation that sends it.</summary>
    private sealed class FailOnceObserver : IWorkflowTriggerIndexObserver
    {
        private int _calls;

        public ValueTask OnTriggersIndexedAsync(WorkflowTriggerIndexSnapshot snapshot, CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _calls) == 1
                ? ValueTask.FromException(new InvalidOperationException("Observer projection failed."))
                : ValueTask.CompletedTask;
    }

    /// <summary>A point one call stops at, once, until released, so that a concurrent call can run first.</summary>
    private sealed class Latch
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => _reached.Task;

        public Task PassAsync() => _reached.TrySetResult() ? _released.Task : Task.CompletedTask;

        public void Release() => _released.TrySetResult();
    }

    /// <summary>A held call, and its pending result.</summary>
    private sealed class Race<T>(ActivationNode loser, Task<T> losing, Latch latch) : IAsyncDisposable
    {
        public ActivationNode Loser => loser;

        /// <summary>Lets the held call go on, and returns its result.</summary>
        public Task<T> ReleaseAsync()
        {
            latch.Release();
            return losing;
        }

        public ValueTask DisposeAsync() => loser.DisposeAsync();
    }

    /// <summary>
    /// A switch that runs a hook before an activation's switch or a discard, once each, and can throw once an
    /// activation's switch has committed, as a provider that loses its answer after committing does.
    /// </summary>
    private sealed class InterceptedSwitch(IWorkflowActivationSwitch inner) : ForwardingActivationSwitch(inner)
    {
        private Func<Task>? _beforeActivate;
        private Func<Task>? _beforeDiscard;
        private Func<Exception>? _afterActivate;

        public Func<Task>? BeforeActivate { init => _beforeActivate = value; }
        public Func<Task>? BeforeDiscard { init => _beforeDiscard = value; }
        public Func<Exception>? AfterActivate { init => _afterActivate = value; }

        public override async ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default)
        {
            await Once(ref _beforeActivate);
            var transition = await base.TryActivateAsync(request, cancellationToken);
            if (Interlocked.Exchange(ref _afterActivate, null) is { } after)
                throw after();
            return transition;
        }

        public override async ValueTask<bool> TryDiscardAsync(string activationId, CancellationToken cancellationToken = default)
        {
            await Once(ref _beforeDiscard);
            return await base.TryDiscardAsync(activationId, cancellationToken);
        }

        private static Task Once(ref Func<Task>? hook) => Interlocked.Exchange(ref hook, null)?.Invoke() ?? Task.CompletedTask;
    }

    /// <summary>
    /// Root-write leases fence the reference GC, which most of these scenarios do not run, so a node takes them, through the
    /// built-in manager on its own clock, only when its stores carry a <see cref="ActivationStores.LeaseClock"/> (#2274).
    /// The activation sequence runs inside the lease, after the checks that answer a call without one, so
    /// <c>beforeSequence</c> holds a call just there, until it is released or the call is cancelled.
    /// </summary>
    private sealed class RootWrites(ActivationStores stores, Func<Task>? beforeSequence) : IWorkflowExecutableRootWriteLeaseManager
    {
        private readonly IWorkflowExecutableRootWriteLeaseManager? _leases = stores.LeaseClock is { } clock
            ? new WorkflowExecutableRootWriteLeaseManager(stores.Executables, Options.Create(GarbageCollectionOptions), clock)
            : null;

        public async ValueTask ExecuteAsync(string artifactId, string leaseId, Func<CancellationToken, ValueTask> write, CancellationToken cancellationToken = default)
        {
            if (_leases is null)
                await SequenceAsync(cancellationToken);
            else
                await _leases.ExecuteAsync(artifactId, leaseId, SequenceAsync, cancellationToken);

            async ValueTask SequenceAsync(CancellationToken token)
            {
                if (beforeSequence is not null)
                    await beforeSequence().WaitAsync(token);
                await write(token);
            }
        }
    }
}

/// <summary>One process's view of the durable activation state: a new one per process over the same database.</summary>
internal sealed record ActivationStores(
    IWorkflowActivationAuthority Authority,
    IWorkflowActivationSwitch Switch,
    IWorkflowTriggerBindingStore Bindings,
    IRecurringTriggerScheduleStore Schedules,
    IWorkflowExecutableSourceReferenceStore References,
    IWorkflowExecutableStore Executables,
    IAsyncDisposable? Lifetime = null)
{
    /// <summary>
    /// Switches one activation's trigger bindings on and its replaced activation's off, in that store alone. A host
    /// never does: its switch changes both stores with the slot. The scenarios that hold each store to its own rules do.
    /// </summary>
    public required Func<string, string?, Task> SwitchBindings { get; init; }

    /// <summary><see cref="SwitchBindings"/>, for the recurring schedules.</summary>
    public required Func<string, string?, Task> SwitchSchedules { get; init; }

    private static readonly TimeProvider Clock = new FixedTimeProvider(WorkflowActivationCrashContract.Now);

    /// <summary>
    /// The process's clock for root-write leases. When set, its activations take real leases on <see cref="Executables"/>
    /// and renew them as this clock advances; a clock nobody advances is a process that stopped and never renews.
    /// </summary>
    public TimeProvider? LeaseClock { get; init; }

    /// <summary>In-memory state lives in the store instances, so every process shares one set.</summary>
    public static ActivationStores InMemory()
    {
        var authority = new InMemoryWorkflowActivationAuthority();
        var bindings = new InMemoryWorkflowTriggerBindingStore();
        var schedules = new InMemoryRecurringTriggerScheduleStore();
        var references = new InMemoryWorkflowExecutableSourceReferenceStore();
        var services = new ServiceCollection();
        WorkflowPublicationDefaults.Add(services);
        var switchType = services.Single(descriptor => descriptor.ServiceType == typeof(IWorkflowActivationSwitch)).ImplementationType!;
        var activationSwitch = (IWorkflowActivationSwitch)Activator.CreateInstance(switchType,
            [authority, references, Clock, null, null, Array.Empty<IIngressReservationPolicy>(), bindings, schedules])!;
        return new(
            authority,
            activationSwitch,
            bindings,
            schedules,
            references,
            new InMemoryWorkflowExecutableStore())
        {
            SwitchBindings = Switch(bindings),
            SwitchSchedules = Switch(schedules)
        };

        static Func<string, string?, Task> Switch(IInMemoryActivationProjection projection) => (activationId, replacedActivationId) =>
        {
            ProjectionSteps.Switch(projection, activationId, replacedActivationId);
            return Task.CompletedTask;
        };
    }

    /// <summary>The EF Core stores over <paramref name="context"/>, which the process owns and disposes.</summary>
    public static ActivationStores EntityFramework(RuntimeDbContext context, string scope)
    {
        var access = new FixedAccessor(scope);
        var codec = new HmacRuntimeRecoveryContinuationCodec(Options.Create(new RuntimeRecoveryContinuationOptions
        {
            SigningKey = "ef-runtime-test-recovery-signing-key-32-bytes",
            AllowEphemeralDevelopmentKey = false
        }));
        var authority = new EfWorkflowActivationAuthority(context, access);
        var bindings = new EfWorkflowTriggerBindingStore(context, access);
        var schedules = new EfRecurringTriggerScheduleStore(context, access, codec);
        var references = new EfWorkflowExecutableSourceReferenceStore(context, access, codec);
        return new(
            authority,
            new EfWorkflowActivationSwitch(authority, bindings, references, access, Clock, schedules),
            bindings,
            schedules,
            references,
            new EfWorkflowExecutableStore(context, access),
            context)
        {
            SwitchBindings = (activationId, replacedActivationId) => ProjectionSteps.SwitchAsync(bindings, scope, activationId, replacedActivationId),
            SwitchSchedules = (activationId, replacedActivationId) => ProjectionSteps.SwitchAsync(schedules, scope, activationId, replacedActivationId)
        };
    }
}
