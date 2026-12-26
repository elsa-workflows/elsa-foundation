using System.Text.Json;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Options;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Serving;

/// <summary>
/// The activation coordinator of an engine host (definitions on the engine, owner decision 1). It keeps the old core's
/// duties: it mints or resumes the activation's source reference, runs each sequence under a root-write lease, enforces the
/// channel policy, answers an unchanged republish as <see cref="WorkflowActivationOutcome.AlreadyActive"/>, checks and
/// repairs serving, discards an activation that fails before the switch and reverts one that fails after it, and on
/// deactivate retires the references of the other serving activations. It moves the slot through
/// <see cref="IWorkflowActivationSwitch"/> with reservation claims for recurring start triggers. What serves is its
/// <see cref="EngineServing"/>:
/// <list type="number">
/// <item>Map: the executable becomes a Native workflow (<see cref="NativeExecutableMapper"/>), or the activation fails at
/// <see cref="WorkflowActivationStep.Mapping"/> before anything is minted.</item>
/// <item>Check: the serving set's routes and schedules are built with the candidate in place of what its slot serves; a
/// conflict fails at <see cref="WorkflowActivationStep.ServingCheck"/>.</item>
/// <item>Switch: the slot moves, under the lease.</item>
/// <item>Serve: the workflow joins the registry, the routes are rebuilt, and each schedule is set at the slot's revision.
/// A failure reverts the switch.</item>
/// </list>
/// After each committed activation, deactivation and repair it tells the <see cref="IWorkflowTriggerIndexObserver"/>s, as
/// the old core does, so that Studio's workflow library refreshes; a failure after an activation or a deactivation reverts
/// it. An engine host composes the observers it needs and leaves out the old core's HTTP route table.
/// Activations run one at a time on a host, also across coordinators that share its <see cref="EngineServing"/>.
/// </summary>
public sealed class EngineActivationCoordinator(
    IWorkflowActivationAuthority authority,
    IWorkflowActivationSwitch activationSwitch,
    IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
    IWorkflowExecutableRootWriteLeaseManager rootWriteLeaseManager,
    IWorkflowExecutableStore executableStore,
    IWorkflowTriggerBindingStore triggerBindingStore,
    EngineServing serving,
    IScheduleActors schedules,
    TimeProvider timeProvider,
    IRecurringTriggerScheduleStore? recurringScheduleStore = null,
    ActivationChannelOptions? channels = null,
    IEnumerable<IWorkflowTriggerIndexObserver>? triggerObservers = null,
    ILogger<EngineActivationCoordinator>? logger = null,
    IPersistenceAccessContextAccessor? access = null) : IWorkflowActivationCoordinator
{
    public const string ReplacedRetireReason = "activation-replaced";
    public const string FailedRetireReason = "activation-failed";

    private const int MaximumDiagnosticLength = 512;
    private readonly ActivationChannelOptions _channels = channels ?? new();
    private readonly IReadOnlyCollection<IWorkflowTriggerIndexObserver> _observers = triggerObservers?.ToArray() ?? [];
    private long _appliedTriggerGeneration = -1;
    internal Elsa.Activities.IActivityRegistry? ActivityRegistry { get; init; }
    internal IEngineEventPublicationRegistration? EventPublications { get; init; }
    internal IReadOnlyList<Elsa.Activities.ITriggerIndex> TriggerIndexes { get; init; } = [];
    internal IRuntimePersistenceModeResolver PersistenceModes { get; init; } = new EnginePersistenceModeResolver(PersistenceMode.Balanced);
    internal WorkflowActivationStrategies ActivationStrategies { get; init; } = new([]);

    public bool RequiresInactiveAcknowledgment => EventPublications is not null;

    public async ValueTask<WorkflowActivationResult> ActivateAsync(WorkflowActivationCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Executable);
        ArgumentNullException.ThrowIfNull(command.Reference);
        ArgumentNullException.ThrowIfNull(command.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.SlotName);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.ActivationId);
        ArgumentOutOfRangeException.ThrowIfNegative(command.ExpectedRevision);
        var identity = command.Executable.Identity;
        if (!StringComparer.Ordinal.Equals(command.Reference.ArtifactId, identity.ArtifactId))
            throw new ArgumentException(
                $"The supplied source reference points at artifact '{command.Reference.ArtifactId}' but the executable is '{identity.ArtifactId}'.", nameof(command));

        return await ActivateAsync(new ActivationCandidate(identity, command.Executable, command.Reference, command.SlotName, command.ActivationId,
            command.Source, command.ExpectedRevision, command.OwnershipIntent), cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Workflows with the same content share one stored executable, which names the definition it was first compiled from.
    /// The activation runs under the definition and version its source reference names, as the publish of that definition did.
    /// </remarks>
    public async ValueTask<WorkflowActivationResult> ActivateMaterialAsync(WorkflowMaterialActivationCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.WorkflowDefinitionId);
        ArgumentNullException.ThrowIfNull(command.Material);
        ArgumentNullException.ThrowIfNull(command.Reference);
        ArgumentNullException.ThrowIfNull(command.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.SlotName);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.ActivationId);
        ArgumentOutOfRangeException.ThrowIfNegative(command.ExpectedRevision);
        var reference = command.Reference;
        if (reference.ArtifactId != command.Material.Identity.ArtifactId || reference.DefinitionId != command.WorkflowDefinitionId ||
            reference.Scope != WorkflowExecutableReferenceScope.Published || !reference.IsLive(timeProvider.GetUtcNow()))
            throw new ArgumentException("The source reference must be live, published, and name the activated definition and artifact.", nameof(command));
        if (command.Material.NativeWorkflow is not { } executable)
            return new(false, WorkflowActivationOutcome.Failed, await CurrentSlotAsync(command.WorkflowDefinitionId, command.SlotName),
                Diagnostic: "The engine serves native workflows only.", FailedStep: WorkflowActivationStep.Mapping);

        // Only a store stamps a publication scope. A restored publication can carry the one its earlier source got from the
        // default coordinator; the engine mints an ordinary source, whose tenant the store checks.
        return await ActivateAsync(new ActivationCandidate(PublishedIdentity(executable.Identity, reference), executable,
            reference with { PublicationScope = null }, command.SlotName, command.ActivationId,
            command.Source, command.ExpectedRevision, command.OwnershipIntent), cancellationToken);
    }

    private async ValueTask<WorkflowActivationResult> ActivateAsync(ActivationCandidate candidate, CancellationToken cancellationToken)
    {
        if (!HasPublicationScope())
            return ScopeRefusal(candidate.Identity.DefinitionId, candidate.SlotName);
        if (serving.PrepareExpressionAdmission is { } prepare)
            await prepare().WaitAsync(cancellationToken);
        return await serving.RunAsync(() => ActivateCoreAsync(candidate, cancellationToken), cancellationToken);
    }

    private async ValueTask<WorkflowActivationResult> ActivateCoreAsync(ActivationCandidate command, CancellationToken cancellationToken)
    {
        var identity = command.Identity;
        var definitionId = identity.DefinitionId;
        if (!_channels.Allows(command.SlotName))
            return new(false, WorkflowActivationOutcome.ChannelNotAllowed,
                await authority.FindAsync(definitionId, command.SlotName, cancellationToken) ?? EmptySlot(definitionId, command.SlotName),
                Diagnostic: $"Activation channel '{command.SlotName}' is not declared for this shell.",
                FailedStep: WorkflowActivationStep.ChannelValidation);

        // 1. Map, before a reference is minted or a lease taken, so a refusal leaves nothing to discard.
        Workflow workflow;
        try
        {
            workflow = NativeExecutableMapper.Map(command.Executable, serving.Capabilities, definitionId, activityRegistry: ActivityRegistry);
            ActivationStrategies.Resolve(command.Executable);
        }
        catch (NativeMappingRefusedException refused)
        {
            return new(false, WorkflowActivationOutcome.Failed, await CurrentSlotAsync(definitionId, command.SlotName),
                Diagnostic: Truncate($"{refused.Code}: {refused.Message}"), FailedStep: WorkflowActivationStep.Mapping);
        }

        var slotId = WorkflowActivationSlotIdentity.Create(definitionId, command.SlotName);
        // A same-artifact request is answered from the slot once its activation serves; a slot that serves an activation
        // this host does not serve yet (after a restart) is served first.
        var (occupied, stable) = await ReadServingSlotAsync(definitionId, command.SlotName, cancellationToken);
        if (!stable)
            return PeerAuthorityMoved(occupied ?? EmptySlot(definitionId, command.SlotName));
        if (occupied is { ActiveActivationId: not null })
        {
            var (current, unserved) = await CheckServingAsync(occupied, cancellationToken);
            if (unserved is { FailedStep: not WorkflowActivationStep.ActivityRegistration }) return unserved;
            if (unserved is null && TryResolveSameArtifactNoOp(command, await FindLiveReferenceAsync(current, cancellationToken), current) is { } noOp)
                return noOp;
        }

        // A retained publication still needs to reopen on its original host and remain adoptable on a capable host.
        // Apply the capability check only to a new slot activation, before minting its reference or staging projections.
        var (publishStarts, refusedStart) = CheckTriggerIndexes(workflow, slotId);
        if (refusedStart is not null && CanRefreshPeerPublications && authority is IWorkflowActivationSnapshot snapshot)
        {
            var refresh = await RefreshPeerPublicationsUnderLockAsync(snapshot, cancellationToken, retryMoves: true);
            if (refresh == PeerRefreshResult.Moved)
                return PeerAuthorityMoved(await CurrentSlotAsync(definitionId, command.SlotName));
            if (refresh == PeerRefreshResult.Applied)
                (publishStarts, refusedStart) = CheckTriggerIndexes(workflow, slotId);
        }
        refusedStart ??= await AdmitTriggersAsync(workflow, cancellationToken);
        if (refusedStart is { } refusal)
            return new(false, WorkflowActivationOutcome.Failed, occupied ?? EmptySlot(definitionId, command.SlotName),
                Diagnostic: Truncate($"{refusal.Code}: {refusal.Message}"), FailedStep: WorkflowActivationStep.Mapping);

        // 2. Check the routes and schedules over the serving set with the candidate in its slot's place.
        var requested = WithRequestStartMode(new(slotId, definitionId, command.SlotName, command.ActivationId, workflow, 0)
        {
            PublishStarts = publishStarts
        }, command.Executable);
        EngineServingPlan? plan;
        try
        {
            plan = await PlanActivationAsync(requested, cancellationToken);
        }
        catch (Exception refused) when (refused is ArgumentException or InvalidOperationException)
        {
            return new(false, WorkflowActivationOutcome.Failed, await CurrentSlotAsync(definitionId, command.SlotName),
                Diagnostic: Truncate(refused.Message), FailedStep: WorkflowActivationStep.ServingCheck);
        }

        if (plan is null)
            return PeerAuthorityMoved(await authority.FindAsync(definitionId, command.SlotName, cancellationToken) ??
                EmptySlot(definitionId, command.SlotName));
        if ((FindUnsupportedEphemeralStart(command.Executable, plan, publishStarts) ??
             FindUnsupportedActivationStrategy(command.Executable, plan, publishStarts)) is { } unsupported)
            return new(false, WorkflowActivationOutcome.Failed, occupied ?? EmptySlot(definitionId, command.SlotName),
                Diagnostic: Truncate($"{unsupported.Code}: {unsupported.Message}"), FailedStep: WorkflowActivationStep.Mapping);

        var reference = command.Reference with
        {
            SourceReferenceId = WorkflowActivationReferenceIdentity.Create(command.ActivationId),
            ActivationId = command.ActivationId,
            SlotId = slotId,
        };

        // The lease is this call's alone, as on the old core (#2274).
        WorkflowActivationResult? result = null;
        try
        {
            var leaseId = $"activation:{command.ActivationId}:{Guid.NewGuid():N}";
            await rootWriteLeaseManager.ExecuteAsync(identity, leaseId, async leaseToken =>
            {
                // Publishing can reuse an artifact with a new source version. Pin the catalog's immutable material
                // under this lease while leaving source provenance and logical definition on the selected publication.
                var material = await executableStore.FindAsync(identity.ArtifactId, leaseToken);
                if (material is null || material.Identity.ArtifactId != identity.ArtifactId ||
                    material.Identity.ArtifactHash != identity.ArtifactHash)
                    throw new InvalidOperationException($"Artifact '{identity.ArtifactId}' does not match the selected publication.");
                var selected = material.Identity == identity ? requested : WithRequestStartMode(requested with
                {
                    Workflow = NativeExecutableMapper.Map(material, serving.Capabilities, definitionId, activityRegistry: ActivityRegistry)
                }, material);
                var selectedPlan = ReferenceEquals(selected, requested) ? plan : serving.Plan(slotId, selected);
                result = await RunSequenceAsync(command, reference, selectedPlan, publishStarts, leaseToken);
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (WorkflowActivationException) { throw; }
        catch (Exception exception) when (exception is WorkflowExecutableRootWriteLeaseUnavailableException or WorkflowExecutableRootWriteLeaseLostException) { throw; }
        catch (Exception exception)
        {
            throw new WorkflowActivationException(definitionId, command.SlotName, command.ActivationId,
                $"Activation '{command.ActivationId}' of definition '{definitionId}' slot '{command.SlotName}' could not acquire its executable retention lease.", exception);
        }

        return result ?? throw new WorkflowActivationException(definitionId, command.SlotName, command.ActivationId,
            $"Activation '{command.ActivationId}' produced no outcome; the retention lease did not run the activation sequence.");
    }

    private async ValueTask<EngineServingPlan?> PlanActivationAsync(EngineServedSlot candidate, CancellationToken token)
    {
        try { return serving.Plan(candidate.SlotId, candidate); }
        catch (ServedTriggerConflictException) when (CanRefreshPeerPublications && authority is IWorkflowActivationSnapshot snapshot)
        {
            // A peer may have removed the conflicting slot since this node last refreshed.
            var refresh = await RefreshPeerPublicationsUnderLockAsync(snapshot, token, retryMoves: true);
            return refresh == PeerRefreshResult.Moved ? null : serving.Plan(candidate.SlotId, candidate);
        }
    }

    private async ValueTask<WorkflowActivationResult> RunSequenceAsync(ActivationCandidate command, WorkflowExecutableSourceReference reference,
        EngineServingPlan plan, IReadOnlyDictionary<string, Elsa.Activities.TriggerStart> publishStarts, CancellationToken cancellationToken)
    {
        var definitionId = command.Identity.DefinitionId;
        try
        {
            reference = await MintOrResumeSourceReferenceAsync(reference, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (SourceReferenceResumeConflictException conflict)
        {
            return new(false, WorkflowActivationOutcome.Failed, await CurrentSlotAsync(definitionId, command.SlotName),
                Diagnostic: Truncate(SafeMessage(conflict)), FailedStep: WorkflowActivationStep.SourceReferenceMint);
        }
        catch (Exception exception)
        {
            return await AbandonAsync(command, reference, plan, cancellationToken, exception, WorkflowActivationStep.SourceReferenceMint);
        }

        try
        {
            var mode = EventPublications is { SupportsDurableMode: true } && publishStarts.Count != 0
                ? PersistenceModes.Resolve(command.Executable)
                : (PersistenceMode?)null;
            var events = EventPublications is null
                ? []
                : EngineEventClaims.Create(plan, command.Identity, command.ActivationId, reference.CreatedAt, mode, publishStarts);
            EventPublications?.Validate(plan, command.Identity, reference, checked(command.ExpectedRevision + 1), events);
            await PrepareProjectionsAsync(command.ActivationId,
                [.. ScheduleClaims(plan, command.Identity, command.ActivationId, reference.CreatedAt), .. events],
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception exception)
        {
            return await AbandonAsync(command, reference, plan, cancellationToken, exception, WorkflowActivationStep.ProjectionPreparation);
        }

        // 3. Switch.
        WorkflowActivationTransition transition;
        try
        {
            transition = await activationSwitch.TryActivateAsync(new WorkflowActivationSlotRequest(definitionId, command.SlotName, command.ActivationId,
                command.Source, command.ExpectedRevision, timeProvider.GetUtcNow(), command.OwnershipIntent), cancellationToken);
        }
        catch (TriggerOperationException exception) when (exception.Code == "route-conflict")
        {
            return await AbandonAsync(command, reference, plan, cancellationToken, exception, WorkflowActivationStep.ServingCheck);
        }
        catch (Exception exception)
        {
            // The switch may have committed before it threw; abandoning reads what it did, since a discard refuses an
            // activation that serves.
            return await AbandonAsync(command, reference, plan, cancellationToken, exception, WorkflowActivationStep.SlotTransition);
        }

        if (StringComparer.Ordinal.Equals(transition.ReplacedActivationId, command.ActivationId))
            transition = transition with { ReplacedActivationId = null, ReplacedSource = null };
        if (!transition.Succeeded)
        {
            var refused = await AbandonAsync(command, reference, plan,
                _ => new(false, WorkflowActivationOutcome.Conflict, transition.Slot, Conflict: transition.Conflict,
                    Diagnostic: Truncate(transition.Diagnostic ?? "The activation slot transition was refused.")),
                "lost its slot transition to another call activating it");
            cancellationToken.ThrowIfCancellationRequested();
            return refused;
        }

        // An Event generation committed with the slot can already be selected by another owner. Serving recovery
        // and observer refresh on this path must preserve that committed generation.
        RuntimeEventPublication? eventPublication;
        try { eventPublication = await ReadEventPublicationAsync(transition.Slot, CancellationToken.None); }
        catch (Exception error) when (EventPublications is not null)
        {
            return EventPublicationPending(transition.Slot, error);
        }

        // 4. Serve, then tell the trigger observers (Studio's workflow library among them). The activation stands from here
        // on, so a cancellation does not stop the serving it needs; a failure of either reverts it.
        try
        {
            await ServeAsync(plan, transition.Slot.Revision, CancellationToken.None, publication: eventPublication);
        }
        catch (Exception exception)
        {
            return eventPublication is null
                ? await RevertAsync(command, reference, plan, transition, exception, WorkflowActivationStep.ProjectionActivation)
                : EventPublicationPending(transition.Slot, exception);
        }
        try
        {
            await NotifyObserversAsync(definitionId, command.Identity.ArtifactId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            if (eventPublication is null)
                return await RevertAsync(command, reference, plan, transition, exception, WorkflowActivationStep.TriggerObserverNotification);
            LogEventObserverFailure(transition.Slot, exception);
        }

        return await ApplyEventPublicationAsync(transition.Slot, eventPublication, CancellationToken.None) ??
            new(true, WorkflowActivationOutcome.Activated, transition.Slot, reference, transition.ReplacedActivationId);
    }

    // ---- serving -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Serves <paramref name="plan"/>: its workflow joins the registry and its routes replace the table, then each schedule of
    /// the workflow it serves is set at <paramref name="revision"/>, and each schedule that only the workflow it replaces had is
    /// stopped. A managed owner reconciles the Runtime transaction's schedule controls separately, so it only checks the active
    /// claims here.
    /// </summary>
    /// <param name="replaced">
    /// The workflow whose schedules the slot served before, when this host may not serve it (a deactivation after a restart);
    /// otherwise what the slot serves on this host.
    /// </param>
    private async ValueTask ServeAsync(EngineServingPlan plan, long revision, CancellationToken cancellationToken, Workflow? replaced = null,
        WorkflowExecutableSourceReference? restoredSource = null, RuntimeEventPublication? publication = null)
    {
        var state = plan.State;
        NativeSchedule[] after = [];
        if (plan.Served is { } served)
        {
            after = state.Schedules.All.Where(schedule => schedule.Workflow == served.Workflow.Id &&
                schedule.Definition == served.DefinitionId).ToArray();
            await RequireScheduleClaimsAsync(served, after, cancellationToken);
            // The slot's revision is known only once the switch commits.
            var committed = WithPublishStarts(state.Slots[plan.SlotId] with { Revision = revision }, publication);
            if (serving.ProtectsRequestStarts && committed.RequestStarts is { Count: > 0 })
                committed = committed with { RequestPublication = await ReadRequestPublicationAsync(committed, restoredSource, cancellationToken) };
            state = state with { Slots = new Dictionary<string, EngineServedSlot>(state.Slots, StringComparer.Ordinal) { [plan.SlotId] = committed } };
        }
        var before = (replaced ?? serving.Find(plan.SlotId)?.Workflow) is { } previous ? serving.SchedulesOf(previous) : [];
        serving.Apply(plan with { State = state });
        if (schedules is not RuntimeManagedScheduleActors)
        {
            foreach (var schedule in after)
                await schedules.SetAsync(schedule.Key, revision, Recurring(schedule), schedule.StartKey, cancellationToken);
            foreach (var schedule in before.Where(old => after.All(now => now.Key != old.Key)))
                await schedules.StopAsync(schedule.Key, revision, cancellationToken);
        }
        await ApplyTriggerIndexesAsync(cancellationToken);
    }

    private static EngineServedSlot WithPublishStarts(EngineServedSlot served, RuntimeEventPublication? publication) =>
        publication is null ? served : served with
        {
            PublishStarts = publication.Entries.ToDictionary(entry => entry.Node,
                entry => new Elsa.Activities.TriggerStart(entry.Key, Elsa.Activities.TriggerReach.Publish), StringComparer.Ordinal)
        };

    private async ValueTask RequireScheduleClaimsAsync(EngineServedSlot served, NativeSchedule[] expected, CancellationToken token)
    {
        if (!schedules.RequiresPublicationClaims || expected.Length == 0) return;
        var claims = (await ReadPublicationClaimsAsync(served.ActivationId, token))
            .Where(claim => claim.StimulusType == RuntimeScheduleOccurrence.ReservationType).ToArray();
        if (claims.Length != expected.Length || expected.Any(schedule => !claims.Any(claim => EngineScheduleClaim.Matches(claim, served, schedule))))
            throw new InvalidOperationException("The activation's schedules need publication claims before they can be served.");
    }

    /// <summary>
    /// The start of an Ephemeral workflow that needs a stored run. A schedule and an event hand their start over in the
    /// database, so that none is lost, and an Ephemeral run has no record that could take it over (ADR 0099).
    /// </summary>
    private NativeMappingRefusedException? FindUnsupportedEphemeralStart(WorkflowExecutable executable, EngineServingPlan plan,
        IReadOnlyDictionary<string, Elsa.Activities.TriggerStart> publishStarts)
    {
        if (PersistenceModes.Resolve(executable) != PersistenceMode.Ephemeral) return null;
        var (node, start) = FindSchedule(plan) is { } scheduled ? (scheduled.Node, "a schedule") : (publishStarts.Keys.Order(StringComparer.Ordinal).FirstOrDefault(), "an event");
        return node is null ? null : NativeMappingRefusedException.PersistenceMode(node,
            $"It starts the workflow on {start}, which an Ephemeral workflow does not support. Set the workflow's persistence mode to Balanced or Durable.",
            NativeExecutableMapper.DisplayNameOf(executable, node));
    }

    private static NativeSchedule? FindSchedule(EngineServingPlan plan)
    {
        var workflow = plan.Served!.Workflow;
        return plan.State.Schedules.All.FirstOrDefault(schedule => schedule.Workflow == workflow.Id && schedule.Definition == workflow.Definition);
    }

    /// <summary>
    /// Refuses a strategy that would not hold: the active runs of an Ephemeral workflow are not recorded, or the workflow starts
    /// on something that carries no correlation id and the strategy needs one. An event can carry one.
    /// </summary>
    private NativeMappingRefusedException? FindUnsupportedActivationStrategy(WorkflowExecutable executable, EngineServingPlan plan,
        IReadOnlyDictionary<string, Elsa.Activities.TriggerStart> publishStarts)
    {
        if (ActivationStrategies.Resolve(executable) is not { } strategy) return null;
        if (PersistenceModes.Resolve(executable) == PersistenceMode.Ephemeral)
            return Refuse(executable.RootActivity.ExecutableNodeId,
                $"Activation strategy '{strategy.DisplayName}' needs recorded runs, which an Ephemeral workflow does not have. Set the workflow's persistence mode to Balanced or Durable.");
        if (!strategy.RequiresCorrelationId) return null;
        var (node, start) = FindSchedule(plan) is { } scheduled ? (scheduled.Node, "a schedule") :
            plan.State.Slots[plan.SlotId].RequestStarts?.Keys.Order(StringComparer.Ordinal).FirstOrDefault() is { } requested ? (requested, "an HTTP request") :
            (publishStarts.Where(item => !EventKey.Is(item.Value.Key)).Select(item => item.Key).Order(StringComparer.Ordinal).FirstOrDefault(), "a trigger");
        return node is null ? null : Refuse(node,
            $"It starts the workflow on {start}, which has no correlation id. Activation strategy '{strategy.DisplayName}' needs one. Choose another strategy.");

        NativeMappingRefusedException Refuse(string node, string reason) =>
            NativeMappingRefusedException.ActivationStrategy(node, reason, NativeExecutableMapper.DisplayNameOf(executable, node));
    }

    private EngineServedSlot WithRequestStartMode(EngineServedSlot slot, WorkflowExecutable executable) =>
        slot with { RequestStartMode = PersistenceModes.Resolve(executable).ToString() };

    private async ValueTask<WorkflowPublishedStart> ReadRequestPublicationAsync(EngineServedSlot slot,
        WorkflowExecutableSourceReference? source, CancellationToken token)
    {
        var sourceId = WorkflowActivationReferenceIdentity.Create(slot.ActivationId);
        source ??= await sourceReferenceStore.FindAsync(sourceId, token);
        if (source is null || source.SourceReferenceId != sourceId || source.Scope != WorkflowExecutableReferenceScope.Published ||
            source.ArtifactId != slot.Workflow.Id || source.DefinitionId != slot.DefinitionId || source.SlotId != slot.SlotId ||
            source.ActivationId != slot.ActivationId || !source.IsLive(timeProvider.GetUtcNow()) ||
            (serving.PublicationScope is { } scope && ((source.TenantId ?? PersistenceScope.DefaultValue) != scope.Value ||
                source.PublicationScope is { } sourceScope && sourceScope != scope)))
            throw new InvalidOperationException("The activation needs an exact live source reference before serving its HTTP starts.");

        return EngineSourceStamp.Published(source, slot, subjectId: null);
    }

    private static RecurringSchedule Recurring(NativeSchedule schedule) =>
        new(schedule.Kind == NativeSchedule.Cron ? RecurringSchedule.Cron : RecurringSchedule.Interval, schedule.Value);

    /// <summary>
    /// Serving failed after the switch committed: the switch reverts this call's transition while the slot still stands
    /// where it left it, and the serving state and schedules return to what the slot serves then.
    /// </summary>
    private async ValueTask<WorkflowActivationResult> RevertAsync(ActivationCandidate command, WorkflowExecutableSourceReference reference,
        EngineServingPlan plan, WorkflowActivationTransition transition, Exception failure, WorkflowActivationStep failedStep)
    {
        var definitionId = command.Identity.DefinitionId;
        logger?.LogWarning(failure, "Activation {ActivationId} of definition {DefinitionId} slot {SlotName} could not be served; reverting",
            command.ActivationId, definitionId, command.SlotName);
        var failures = new List<string>();
        var reverted = false;
        await CaptureAsync(failures, "Authority compensation", async () =>
        {
            reverted = await activationSwitch.TryRevertAsync(new WorkflowActivationRevert(transition, reference, command.Source, timeProvider.GetUtcNow()),
                CancellationToken.None);
            if (!reverted)
                throw new InvalidOperationException("the slot moved on after this activation's transition, so it was left to the writer that moved it.");
        });
        var slot = await CurrentSlotAsync(definitionId, command.SlotName);
        if (reverted)
        {
            await CaptureAsync(failures, "Serving compensation", async () =>
            {
                await ServeAsync(serving.Plan(plan.SlotId, plan.Previous), slot.Revision, CancellationToken.None);
            });
            await CaptureAsync(failures, "Observer compensation", () =>
                NotifyObserversAsync(definitionId, plan.Previous?.Workflow.Id ?? command.Identity.ArtifactId, CancellationToken.None));
        }

        var compensationFailure = failures.Count == 0 ? null : string.Join(" ", failures);
        return new(false, WorkflowActivationOutcome.Failed, slot, ReplacedActivationId: transition.ReplacedActivationId,
            Diagnostic: Truncate(Join(SafeMessage(failure), compensationFailure)), FailedStep: failedStep,
            CompensationDiagnostic: compensationFailure);
    }

    // ---- deactivation --------------------------------------------------------------------------------------------

    public async ValueTask<WorkflowActivationResult> DeactivateAsync(WorkflowDeactivationCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Executable);
        ArgumentNullException.ThrowIfNull(command.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.SlotName);
        ArgumentOutOfRangeException.ThrowIfNegative(command.ExpectedRevision);

        return await DeactivateAsync(new DeactivationCandidate(command.Executable.Identity.DefinitionId, command.Executable.Identity.ArtifactId,
            command.Executable, command.SlotName, command.Source, command.ExpectedRevision), cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<WorkflowActivationResult> DeactivateMaterialAsync(WorkflowMaterialDeactivationCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.WorkflowDefinitionId);
        ArgumentNullException.ThrowIfNull(command.Material);
        ArgumentNullException.ThrowIfNull(command.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.SlotName);
        ArgumentOutOfRangeException.ThrowIfNegative(command.ExpectedRevision);

        return await DeactivateAsync(new DeactivationCandidate(command.WorkflowDefinitionId, command.Material.Identity.ArtifactId,
            command.Material.NativeWorkflow, command.SlotName, command.Source, command.ExpectedRevision), cancellationToken);
    }

    private async ValueTask<WorkflowActivationResult> DeactivateAsync(DeactivationCandidate candidate, CancellationToken cancellationToken)
    {
        if (!HasPublicationScope())
            return ScopeRefusal(candidate.DefinitionId, candidate.SlotName);
        return await serving.RunAsync(() => DeactivateCoreAsync(candidate, cancellationToken), cancellationToken);
    }

    private async ValueTask<WorkflowActivationResult> DeactivateCoreAsync(DeactivationCandidate command, CancellationToken cancellationToken)
    {
        var definitionId = command.DefinitionId;
        var slot = await authority.FindAsync(definitionId, command.SlotName, cancellationToken);
        if (slot?.ActiveActivationId is not { } activationId)
        {
            var empty = slot ?? EmptySlot(definitionId, command.SlotName);
            return await EnsureEventPublicationAsync(empty, cancellationToken) ??
                new(true, WorkflowActivationOutcome.AlreadyInactive, empty);
        }

        // What the slot serves, whether or not this host serves it (after a restart it may not), so its schedules are stopped.
        var served = await ServedOrMappedAsync(slot, activationId, command.Executable, cancellationToken);

        WorkflowActivationTransition transition;
        IReadOnlyCollection<string> others = [];
        IReadOnlyCollection<WorkflowTriggerBinding> claims = [];
        var switchAttempted = false;
        try
        {
            others = await ListOtherServingActivationsAsync(slot.SlotId, activationId, cancellationToken);
            claims = await ReadPublicationClaimsAsync(activationId, cancellationToken);
            switchAttempted = true;
            transition = await activationSwitch.TryDeactivateAsync(
                new(definitionId, command.SlotName, command.Source, command.ExpectedRevision, timeProvider.GetUtcNow()), others, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            // The switch may have committed before it threw. A slot that names no activation now was emptied by it, and the
            // deactivation is finished as one that committed; one that names another was moved by another writer, whose
            // activation is served here as it stands.
            var current = await CurrentSlotAsync(definitionId, command.SlotName);
            if (switchAttempted && current.ActiveActivationId is null && current.Revision > slot.Revision)
            {
                logger?.LogWarning(exception, "The deactivation of definition {DefinitionId} slot {SlotName} committed before its answer was lost; it is finished",
                    definitionId, command.SlotName);
                transition = new WorkflowActivationTransition(true, current, activationId);
            }
            else
            {
                if (current.ActiveActivationId is { } other && other != activationId) await CheckServingAsync(current, CancellationToken.None);
                return new(false, WorkflowActivationOutcome.Failed, current, ReplacedActivationId: activationId,
                    Diagnostic: Truncate(SafeMessage(exception)), FailedStep: WorkflowActivationStep.SlotTransition);
            }
        }
        if (!transition.Succeeded)
            return new(false, WorkflowActivationOutcome.Conflict, transition.Slot, ReplacedActivationId: activationId, Conflict: transition.Conflict,
                Diagnostic: Truncate(transition.Diagnostic ?? "The activation slot transition was refused."));

        // 5. The slot stops serving: it leaves the serving set and the routes, and each schedule is stopped, then its run
        // removed. The registry keeps the workflow for the instances that run it. The deactivation stands either way: a
        // schedule that could not be stopped is reported in the result and the log.
        RuntimeEventPublication? eventPublication;
        try { eventPublication = await ReadEventPublicationAsync(transition.Slot, CancellationToken.None); }
        catch (Exception error) when (EventPublications is not null)
        {
            return EventPublicationPending(transition.Slot, error);
        }
        string? servingFailure = null;
        try
        {
            await ServeAsync(serving.Plan(slot.SlotId, null), transition.Slot.Revision, CancellationToken.None, served?.Workflow);
        }
        catch (Exception exception)
        {
            servingFailure = $"Serving compensation failed: {SafeMessage(exception)}";
            logger?.LogError(exception, "Definition {DefinitionId} slot {SlotName} is deactivated, but its schedules could not all be stopped", definitionId, command.SlotName);
        }

        try
        {
            await NotifyObserversAsync(definitionId, served?.Workflow.Id ?? command.ArtifactId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            if (eventPublication is null)
                return await FailDeactivationAsync(command, slot, served, claims, transition, exception);
            LogEventObserverFailure(transition.Slot, exception);
        }

        await RetireReferencesAsync(slot, others);
        return await ApplyEventPublicationAsync(transition.Slot, eventPublication, CancellationToken.None) ??
            new(true, WorkflowActivationOutcome.Deactivated, transition.Slot, ReplacedActivationId: activationId,
            Diagnostic: servingFailure, CompensationDiagnostic: servingFailure);
    }

    /// <summary>
    /// A trigger observer failed after the deactivation committed, which fails it, as on the old core: the activation is
    /// prepared again and switched back on at the revision the deactivation produced, so a writer that moved the slot since
    /// keeps it, and it serves again.
    /// </summary>
    private async ValueTask<WorkflowActivationResult> FailDeactivationAsync(DeactivationCandidate command, WorkflowActivationSlot slot,
        EngineServedSlot? served, IReadOnlyCollection<WorkflowTriggerBinding> claims, WorkflowActivationTransition transition, Exception failure)
    {
        var definitionId = slot.WorkflowDefinitionId;
        var activationId = slot.ActiveActivationId!;
        logger?.LogWarning(failure, "Deactivation of activation {ActivationId} of definition {DefinitionId} slot {SlotName} failed at its trigger observers; compensating",
            activationId, definitionId, slot.SlotName);
        var failures = new List<string>();
        WorkflowActivationTransition? restored = null;
        await CaptureAsync(failures, "Projection preparation", () => PrepareProjectionsAsync(activationId, claims, CancellationToken.None));
        await CaptureAsync(failures, "Authority compensation", async () =>
        {
            restored = await activationSwitch.TryActivateAsync(new WorkflowActivationSlotRequest(definitionId, slot.SlotName, activationId, command.Source,
                transition.Slot.Revision, timeProvider.GetUtcNow()), CancellationToken.None);
            if (!restored.Succeeded)
                throw new InvalidOperationException($"The deactivation slot transition could not be restored: {restored.Diagnostic}");
        });
        if (restored is { Succeeded: true })
        {
            if (served is not null && (served.Workflow.ActivationStrategy is not { } strategy || ActivationStrategies.Find(strategy) is not null))
                await CaptureAsync(failures, "Serving compensation", () =>
                    ServeAsync(serving.Plan(slot.SlotId, served), restored.Slot.Revision, CancellationToken.None));
            await CaptureAsync(failures, "Observer compensation", () =>
                NotifyObserversAsync(definitionId, served?.Workflow.Id ?? command.ArtifactId, CancellationToken.None));
        }

        var compensationFailure = failures.Count == 0 ? null : string.Join(" ", failures);
        return new(false, WorkflowActivationOutcome.Failed, await CurrentSlotAsync(definitionId, slot.SlotName), ReplacedActivationId: activationId,
            Diagnostic: Truncate(Join(SafeMessage(failure), compensationFailure)), FailedStep: WorkflowActivationStep.TriggerObserverNotification,
            CompensationDiagnostic: compensationFailure);
    }

    /// <summary>
    /// What <paramref name="slot"/>'s activation serves: this host's serving entry when it serves it, else its executable
    /// mapped again (the activation's reference names it; <paramref name="fallback"/> when it cannot be read). Null when it
    /// does not map, since then it never served here.
    /// </summary>
    private async ValueTask<EngineServedSlot?> ServedOrMappedAsync(WorkflowActivationSlot slot, string activationId, WorkflowExecutable? fallback,
        CancellationToken cancellationToken)
    {
        if (serving.Find(slot.SlotId) is { } served && served.ActivationId == activationId) return served;
        var executable = fallback;
        try
        {
            if (await sourceReferenceStore.FindAsync(WorkflowActivationReferenceIdentity.Create(activationId), cancellationToken) is { } reference &&
                await executableStore.FindAsync(reference.ArtifactId, cancellationToken) is { } stored)
                executable = stored;
        }
        catch (Exception exception) when (NotRequestedCancellation(exception, cancellationToken))
        {
            logger?.LogWarning(exception, "The executable of activation {ActivationId} could not be read; the deactivation's own is used", activationId);
        }
        if (executable is null) return null;
        try
        {
            return new(slot.SlotId, slot.WorkflowDefinitionId, slot.SlotName, activationId,
                NativeExecutableMapper.Map(executable, serving.Capabilities, slot.WorkflowDefinitionId, activityRegistry: ActivityRegistry), slot.Revision);
        }
        catch (NativeMappingRefusedException) { return null; }
    }

    private async ValueTask<IReadOnlyCollection<string>> ListOtherServingActivationsAsync(string slotId, string activationId, CancellationToken cancellationToken)
    {
        var others = new SortedSet<string>(await triggerBindingStore.ListServingActivationIdsAsync(slotId, cancellationToken), StringComparer.Ordinal);
        if (recurringScheduleStore is not null)
            others.UnionWith(await recurringScheduleStore.ListServingActivationIdsAsync(slotId, cancellationToken));
        others.Remove(activationId);
        return others;
    }

    private bool HasPublicationScope() => serving.PublicationScope is not { } expected ||
        access?.Current is { AccessPolicy: PersistenceAccessPolicy.Ordinary, AcrossScopes: false } current &&
        current.Scope == expected;

    private WorkflowActivationResult ScopeRefusal(string definitionId, string slotName) =>
        new(false, WorkflowActivationOutcome.Failed, EmptySlot(definitionId, slotName),
            Diagnostic: "This engine shell serves publications for its configured tenant only.",
            FailedStep: WorkflowActivationStep.ProjectionActivation);

    // ---- ensuring serving ----------------------------------------------------------------------------------------

    internal bool CanRefreshPeerPublications =>
        authority is IWorkflowActivationSnapshot { SupportsPeerRefresh: true } && schedules is RuntimeManagedScheduleActors;

    /// <summary>Reconciles this node's serving projection from the shared publication authority.</summary>
    internal async ValueTask<bool> RefreshPeerPublicationsAsync(CancellationToken cancellationToken)
    {
        if (!CanRefreshPeerPublications || !HasPublicationScope() || authority is not IWorkflowActivationSnapshot snapshot)
            throw new InvalidOperationException("Peer publication refresh requires a scoped shared activation snapshot and managed schedules.");

        if (ServesSnapshot(await snapshot.ListActiveAsync(cancellationToken)))
            return false;

        var result = await serving.RunAsync(() => RefreshPeerPublicationsUnderLockAsync(snapshot, cancellationToken), cancellationToken);
        return result == PeerRefreshResult.Applied;
    }

    /// <summary>
    /// Serves the publication <paramref name="source"/> names if another host made it since this one last looked. One that
    /// this host can't serve stays unserved, and changes nothing for the others.
    /// </summary>
    internal async ValueTask ServePeerPublicationAsync(WorkflowExecutableSourceReference source, CancellationToken cancellationToken) =>
        await serving.RunAsync(async () =>
        {
            var slot = (await authority.ListByDefinitionAsync(source.DefinitionId, cancellationToken))
                .FirstOrDefault(slot => slot.SlotId == source.SlotId && slot.ActiveActivationId == source.ActivationId);
            if (slot is not { ActiveActivationId: { } activation } || serving.Find(slot.SlotId)?.IsNamedBy(slot) == true)
                return false;

            var material = new EnginePeerRouteGuard(sourceReferenceStore, executableStore, serving, ActivityRegistry);
            var stamp = new WorkflowActivationStamp(slot.SlotId, slot.WorkflowDefinitionId, slot.SlotName, activation, slot.Revision);
            if (await ReadPeerPublicationAsync(stamp, material, cancellationToken) is not { } publication)
                return false;

            try { serving.Apply(serving.Plan(slot.SlotId, publication)); }
            catch (ServedTriggerConflictException conflict)
            {
                // Its route can belong to a publication that is gone. The next refresh sees both.
                logger?.LogWarning(conflict, "Activation {ActivationId} can't be served on this peer yet", activation);
                return false;
            }

            // It is served now, so no refresh would apply its triggers later.
            await ApplyTriggerIndexesAsync(CancellationToken.None);
            return true;
        }, cancellationToken);

    private enum PeerRefreshResult { Unchanged, Applied, Moved }

    private async ValueTask<(WorkflowActivationSlot? Slot, bool Stable)> ReadServingSlotAsync(
        string definitionId, string slotName, CancellationToken token)
    {
        var slot = await authority.FindAsync(definitionId, slotName, token);
        if (slot is not { ActiveActivationId: { } activation } || !CanRefreshPeerPublications ||
            authority is not IWorkflowActivationSnapshot snapshot ||
            serving.Find(slot.SlotId) is { } local && local.Revision == slot.Revision && local.ActivationId == activation)
            return (slot, true);

        var result = await RefreshPeerPublicationsUnderLockAsync(snapshot, token, retryMoves: true);
        if (result == PeerRefreshResult.Moved) return (slot, false);
        var latest = await authority.FindAsync(definitionId, slotName, token);
        var stable = latest is not { ActiveActivationId: { } latestId } ||
            latest.Revision == slot.Revision && latestId == activation ||
            serving.Find(latest.SlotId) is { } refreshed && refreshed.Revision == latest.Revision && refreshed.ActivationId == latestId;
        return (latest, stable);
    }

    private static WorkflowActivationResult PeerAuthorityMoved(WorkflowActivationSlot slot) =>
        new(false, WorkflowActivationOutcome.Conflict, slot, Conflict: WorkflowActivationConflict.RevisionMismatch,
            Diagnostic: "The active publications changed during route validation. Retry the publication.");

    private bool ServesSnapshot(IReadOnlyCollection<WorkflowActivationStamp> active)
    {
        var local = serving.Slots.ToDictionary(slot => slot.SlotId, StringComparer.Ordinal);
        return local.Count == active.Count && active.All(slot => EnginePeerRouteGuard.Matches(local.GetValueOrDefault(slot.SlotId), slot));
    }

    private async ValueTask<PeerRefreshResult> RefreshPeerPublicationsUnderLockAsync(IWorkflowActivationSnapshot snapshot, CancellationToken token,
        bool retryMoves = false)
    {
        var material = new EnginePeerRouteGuard(sourceReferenceStore, executableStore, serving, ActivityRegistry);
        for (var remaining = retryMoves ? 3 : 1; remaining > 0; remaining--)
        {
            var active = await snapshot.ListActiveAsync(token);
            if (ServesSnapshot(active))
            {
                await ApplyTriggerIndexesAsync(token);
                return PeerRefreshResult.Unchanged;
            }

            var publications = new List<EngineServedSlot>(active.Count);
            foreach (var slot in active)
            {
                var served = serving.Find(slot.SlotId);
                if (EnginePeerRouteGuard.Matches(served, slot))
                    publications.Add(served!);
                else if (await ReadPeerPublicationAsync(slot, material, token) is { } refreshed)
                    publications.Add(refreshed);
            }

            var confirmed = await snapshot.ListActiveAsync(token);
            if (!active.OrderBy(slot => slot.SlotId, StringComparer.Ordinal)
                .SequenceEqual(confirmed.OrderBy(slot => slot.SlotId, StringComparer.Ordinal)))
                continue;

            // Build from the confirmed result. Departed routes no longer conflict with their replacements.
            serving.ApplyPeerPublications(serving.PlanPeerPublications(publications));
            await ApplyTriggerIndexesAsync(token);
            return PeerRefreshResult.Applied;
        }

        return PeerRefreshResult.Moved;
    }

    private async ValueTask<EngineServedSlot?> ReadPeerPublicationAsync(WorkflowActivationStamp slot, EnginePeerRouteGuard material,
        CancellationToken cancellationToken)
    {
        try
        {
            // The shared switch owns reservations, schedule claims and Event adoption. A peer only reads them.
            if (!(await ProjectionStatesAsync(slot.ActivationId, cancellationToken)).All(state => state == WorkflowActivationProjectionState.Active))
                return null;

            var (materialSlot, source, executable) = await material.ReadAsync(slot, cancellationToken);
            ActivationStrategies.Resolve(executable);
            var served = WithRequestStartMode(materialSlot, executable);
            if (TriggerIndexes.Count > 0 && EventPublications is { } events)
                served = WithPublishStarts(served, await events.ReadAsync(slot.SlotId, slot.Revision, cancellationToken));
            await RequireScheduleClaimsAsync(served, [.. serving.SchedulesOf(served.Workflow)], cancellationToken);
            var publication = await ReadRequestPublicationAsync(served, source, cancellationToken);
            return serving.ProtectsRequestStarts ? served with { RequestPublication = publication } : served;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or InvalidDataException)
        {
            logger?.LogWarning(error, "Activation {ActivationId} could not be restored on this peer", slot.ActivationId);
            return null;
        }
    }

    public async ValueTask<WorkflowActivationResult> EnsureServingAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowDefinitionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(slotName);
        if (!HasPublicationScope())
            return ScopeRefusal(workflowDefinitionId, slotName);
        return await serving.RunAsync(async () =>
        {
            var (slot, stable) = await ReadServingSlotAsync(workflowDefinitionId, slotName, cancellationToken);
            if (!stable)
                return PeerAuthorityMoved(slot ?? EmptySlot(workflowDefinitionId, slotName));
            if (slot?.ActiveActivationId is null)
            {
                var empty = slot ?? EmptySlot(workflowDefinitionId, slotName);
                // A slot that serves nothing, while this host still serves something for it (a deactivation whose finish was
                // lost), stops serving here: its routes go, and its schedules are stopped and their runs removed.
                if (serving.Find(empty.SlotId) is not null)
                    await ServeAsync(serving.Plan(empty.SlotId, null), empty.Revision, cancellationToken);
                return await EnsureEventPublicationAsync(empty, cancellationToken) ??
                    new(true, WorkflowActivationOutcome.AlreadyInactive, empty);
            }
            var (current, unserved) = await CheckServingAsync(slot, cancellationToken);
            return unserved ?? new(true, current.ActiveActivationId is null ? WorkflowActivationOutcome.AlreadyInactive : WorkflowActivationOutcome.AlreadyActive, current);
        }, cancellationToken);
    }

    /// <summary>
    /// Serves every active slot, as a host does when it starts (step 6): the live activation references name the definitions
    /// with activations, the slot authority their slots, and each active one is served as <see cref="EnsureServingAsync"/> serves it.
    /// </summary>
    /// <returns>Each active slot's result; a slot that could not be served is reported failed, and the others still serve.</returns>
    public async ValueTask<IReadOnlyList<WorkflowActivationResult>> ServeActiveSlotsAsync(CancellationToken cancellationToken = default)
    {
        if (!HasPublicationScope())
            throw new InvalidOperationException("The publication restore requires the engine shell's configured tenant.");

        var definitions = new SortedSet<string>(StringComparer.Ordinal);
        string? continuation = null;
        do
        {
            var page = await sourceReferenceStore.ListPageAsync(new WorkflowExecutableSourceReferencePageQuery(liveOnly: true, now: timeProvider.GetUtcNow(),
                limit: RuntimeStorePageRequest.MaximumLimit, continuationToken: continuation), cancellationToken);
            foreach (var reference in page.Items)
                if (reference.ActivationId is not null) definitions.Add(reference.DefinitionId);
            continuation = page.NextContinuationToken;
        } while (continuation is not null);

        var results = new List<WorkflowActivationResult>();
        foreach (var slot in await authority.ListByDefinitionIdsAsync([.. definitions], cancellationToken))
            if (slot.ActiveActivationId is not null)
                results.Add(await RestoreServingAsync(slot));
        return results;

        async ValueTask<WorkflowActivationResult> RestoreServingAsync(WorkflowActivationSlot slot)
        {
            while (true)
            {
                var result = await EnsureServingAsync(slot.WorkflowDefinitionId, slot.SlotName, cancellationToken);
                if (result.Outcome != WorkflowActivationOutcome.CommittedPending)
                    return result;
                // Only startup follows a concurrently changed slot here. Callers waiting for a particular
                // publication must receive its exact acknowledgment or a pending result.
                var current = await authority.FindAsync(slot.WorkflowDefinitionId, slot.SlotName, cancellationToken);
                if (current is null || current.Revision <= result.Slot.Revision)
                    return result;
            }
        }
    }

    /// <summary>
    /// Checks that the activation <paramref name="slot"/> names serves: through every projection store (a slot a version
    /// before #2230 left on its way to serving is repaired, as on the old core), and on this host. One this host does not
    /// serve yet, as after a restart, is mapped from its executable and served.
    /// </summary>
    private async ValueTask<(WorkflowActivationSlot Slot, WorkflowActivationResult? Unserved)> CheckServingAsync(WorkflowActivationSlot slot, CancellationToken cancellationToken)
    {
        var activationId = slot.ActiveActivationId!;
        var repaired = false;
        var adopted = false;
        RestorePlan? restore = null;
        var adoption = schedules is RuntimeManagedScheduleActors ? activationSwitch as IWorkflowScheduleAdoption : null;
        try
        {
            for (var repairs = 0; ; repairs++)
            {
                var states = await ProjectionStatesAsync(activationId, cancellationToken);
                if (states.All(state => state == WorkflowActivationProjectionState.Active))
                    break;
                var current = await authority.FindAsync(slot.WorkflowDefinitionId, slot.SlotName, cancellationToken) ?? EmptySlot(slot.WorkflowDefinitionId, slot.SlotName);
                if (current.Revision != slot.Revision)
                    return (current, null);
                if (repairs > 0 || !IsRepairable(states))
                    return (current, NotServingFailure(current, "its projection is missing or replaced, which only a fault or a manual change leaves. " +
                                                                 "Unpublish the slot, which turns every activation serving it off, then publish again."));
                var others = await ListOtherServingActivationsAsync(current.SlotId, activationId, cancellationToken);
                if (adoption is not null)
                {
                    (restore, var refusal) = await PlanRestoreAsync(slot, cancellationToken);
                    if (refusal is not null) return (slot, refusal);
                    var claims = ScheduleClaims(restore!.Serving, restore.Identity, activationId, restore.Source.CreatedAt);
                    if (claims.Length > 0)
                    {
                        if (!await adoption.TryAdoptSchedulesAsync(slot, restore.Source, claims, others, cancellationToken))
                            return await ScheduleAdoptionMovedAsync(slot, cancellationToken);
                        adopted = repaired = true;
                        break;
                    }
                }
                if (await activationSwitch.TryRepairAsync(current, others, cancellationToken))
                {
                    logger?.LogWarning("Activation {ActivationId} of definition {DefinitionId} slot {SlotName} did not serve everywhere and was repaired",
                        activationId, current.WorkflowDefinitionId, current.SlotName);
                    repaired = true;
                    break;
                }
            }

            // 6. Ensure this host serves it.
            var publication = await ReadEventPublicationAsync(slot, cancellationToken);
            var served = serving.Find(slot.SlotId);
            var servesHere = served is not null && served.ActivationId == activationId && served.Revision == slot.Revision &&
                serving.Registry.Contains(served.Workflow.Id);
            if (restore is null && !servesHere)
            {
                (restore, var refusal) = await PlanRestoreAsync(slot, cancellationToken);
                if (refusal is not null) return (slot, refusal);
            }
            if (!servesHere && adoption is not null && !adopted)
            {
                var claims = ScheduleClaims(restore!.Serving, restore.Identity, activationId, restore.Source.CreatedAt);
                if (claims.Length > 0 && !await adoption.TryAdoptSchedulesAsync(slot, restore.Source, claims, [], cancellationToken))
                    return await ScheduleAdoptionMovedAsync(slot, cancellationToken);
            }
            if (servesHere)
            {
                await ApplyTriggerIndexesAsync(cancellationToken);
                if (repaired || publication is not null) await NotifyServingAsync(slot, served!.Workflow.Id);
                return (slot, await ApplyEventPublicationAsync(slot, publication, cancellationToken));
            }
            await ServeAsync(restore!.Serving, slot.Revision, cancellationToken, restoredSource: restore.Source, publication: publication);
            logger?.LogInformation("Activation {ActivationId} of definition {DefinitionId} slot {SlotName} serves on this host again",
                activationId, slot.WorkflowDefinitionId, slot.SlotName);
            if (repaired || publication is not null) await NotifyServingAsync(slot, restore.Identity.ArtifactId);
            return (slot, await ApplyEventPublicationAsync(slot, publication, cancellationToken));
        }
        catch (Exception exception) when (NotRequestedCancellation(exception, cancellationToken))
        {
            logger?.LogError(exception, "Whether activation {ActivationId} of definition {DefinitionId} slot {SlotName} serves could not be checked or repaired",
                activationId, slot.WorkflowDefinitionId, slot.SlotName);
            return (slot, NotServingFailure(slot, $"whether it serves could not be checked or repaired: {SafeMessage(exception)}"));
        }
    }

    private sealed record RestorePlan(EngineServingPlan Serving, WorkflowExecutableIdentity Identity, WorkflowExecutableSourceReference Source,
        WorkflowExecutable Executable);

    private async ValueTask<(RestorePlan? Plan, WorkflowActivationResult? Refusal)> PlanRestoreAsync(WorkflowActivationSlot slot, CancellationToken token)
    {
        var activation = slot.ActiveActivationId!;
        var source = await sourceReferenceStore.FindAsync(WorkflowActivationReferenceIdentity.Create(activation), token);
        if (source is null)
            throw new InvalidOperationException($"Activation '{activation}' has no source reference to name its artifact.");
        var executable = await executableStore.FindAsync(source.ArtifactId, token);
        if (executable is null)
            throw new InvalidOperationException($"Artifact '{source.ArtifactId}' of activation '{activation}' is not in the executable store.");
        Workflow workflow;
        try
        {
            workflow = NativeExecutableMapper.Map(executable, serving.Capabilities, slot.WorkflowDefinitionId, activityRegistry: ActivityRegistry);
            ActivationStrategies.Resolve(executable);
        }
        catch (NativeMappingRefusedException refused)
        {
            return (null, NotServingFailure(slot, $"{refused.Code}: {refused.Message}",
                refused.IsRegistrationRefusal ? WorkflowActivationStep.ActivityRegistration : WorkflowActivationStep.Mapping));
        }

        try
        {
            var served = WithRequestStartMode(new(slot.SlotId, slot.WorkflowDefinitionId, slot.SlotName, activation, workflow, slot.Revision), executable);
            var plan = serving.Plan(slot.SlotId, served);
            return (new(plan, PublishedIdentity(executable.Identity, source), source, executable), null);
        }
        catch (Exception refused) when (refused is ArgumentException or InvalidOperationException)
        {
            return (null, NotServingFailure(slot, refused.Message, WorkflowActivationStep.ServingCheck));
        }
    }

    private async ValueTask<(WorkflowActivationSlot Slot, WorkflowActivationResult? Unserved)> ScheduleAdoptionMovedAsync(
        WorkflowActivationSlot slot, CancellationToken token)
    {
        var current = await authority.FindAsync(slot.WorkflowDefinitionId, slot.SlotName, token) ?? EmptySlot(slot.WorkflowDefinitionId, slot.SlotName);
        return current.ActiveActivationId is null && serving.Find(current.SlotId) is null ? (current, null) :
            (current, NotServingFailure(current, "its publication authority changed during schedule adoption. Retry against the current publication."));
    }

    /// <summary>
    /// Tells the trigger observers that the definition's serving changed, as the old core does after each committed
    /// activation, deactivation and repair: with no bindings, since an engine host serves no old-core triggers, and a refresh
    /// required, which Studio's workflow library acts on.
    /// </summary>
    /// <remarks>
    /// Observers are told inside <see cref="EngineServing.RunAsync{T}"/>, whose lock is not reentrant: an observer must not
    /// call back into a coordinator, or it waits on itself.
    /// </remarks>
    private async ValueTask NotifyObserversAsync(string definitionId, string artifactId, CancellationToken cancellationToken)
    {
        foreach (var observer in _observers)
            await observer.OnTriggersIndexedAsync(new WorkflowTriggerIndexSnapshot(artifactId, []) { RequiresProjectionRefresh = true, DefinitionId = definitionId },
                cancellationToken);
    }

    /// <summary>A repaired slot serves already, so an observer that cannot be told is logged; the observers converge on their own.</summary>
    private async ValueTask NotifyServingAsync(WorkflowActivationSlot slot, string artifactId)
    {
        try { await NotifyObserversAsync(slot.WorkflowDefinitionId, artifactId, CancellationToken.None); }
        catch (Exception exception)
        {
            logger?.LogWarning(exception, "Definition {DefinitionId} slot {SlotName} serves, but its trigger observers could not be told", slot.WorkflowDefinitionId, slot.SlotName);
        }
    }

    private async ValueTask<WorkflowActivationProjectionState[]> ProjectionStatesAsync(string activationId, CancellationToken cancellationToken) =>
        recurringScheduleStore is null
            ? [await triggerBindingStore.FindActivationStateAsync(activationId, cancellationToken)]
            : [await triggerBindingStore.FindActivationStateAsync(activationId, cancellationToken), await recurringScheduleStore.FindActivationStateAsync(activationId, cancellationToken)];

    // A slot a version before #2230 left on its way to serving: prepared everywhere, or switched on in some stores and prepared in the others.
    private static bool IsRepairable(IReadOnlyCollection<WorkflowActivationProjectionState> states) =>
        states.Count > 0 && states.All(state => state is WorkflowActivationProjectionState.Prepared or WorkflowActivationProjectionState.Active) &&
        states.Any(state => state == WorkflowActivationProjectionState.Prepared);

    private static WorkflowActivationResult NotServingFailure(WorkflowActivationSlot slot, string reason, WorkflowActivationStep step = WorkflowActivationStep.ProjectionActivation) => new(
        false, WorkflowActivationOutcome.Failed, slot,
        Diagnostic: Truncate($"Activation '{slot.ActiveActivationId}' of definition '{slot.WorkflowDefinitionId}' slot '{slot.SlotName}' is named by the slot and does not serve: {reason}"),
        FailedStep: step);

    private ValueTask<RuntimeEventPublication?> ReadEventPublicationAsync(WorkflowActivationSlot slot, CancellationToken token) =>
        EventPublications is not { } publications || slot.Revision == 0
            ? ValueTask.FromResult<RuntimeEventPublication?>(null)
            : publications.ReadAsync(slot.SlotId, slot.Revision, token);

    private async ValueTask<WorkflowActivationResult?> EnsureEventPublicationAsync(WorkflowActivationSlot slot, CancellationToken token)
    {
        try { return await ApplyEventPublicationAsync(slot, await ReadEventPublicationAsync(slot, token), token); }
        catch (Exception error) when (EventPublications is not null && NotRequestedCancellation(error, token))
        {
            return EventPublicationPending(slot, error);
        }
    }

    private async ValueTask<WorkflowActivationResult?> ApplyEventPublicationAsync(WorkflowActivationSlot slot,
        RuntimeEventPublication? publication, CancellationToken token)
    {
        if (publication is null) return null;
        try
        {
            await EventPublications!.ApplyAsync(publication, token);
            return null;
        }
        catch (Exception error) when (NotRequestedCancellation(error, token))
        {
            return EventPublicationPending(slot, error);
        }
    }

    private WorkflowActivationResult EventPublicationPending(WorkflowActivationSlot slot, Exception error)
    {
        logger?.LogWarning(error, "Event publication for definition {DefinitionId} slot {SlotName} revision {Revision} awaits reconciliation",
            slot.WorkflowDefinitionId, slot.SlotName, slot.Revision);
        return new(false, WorkflowActivationOutcome.CommittedPending, slot,
            Diagnostic: "The publication committed but its Event serving could not be confirmed. Retry the publication or check its serving status.",
            FailedStep: WorkflowActivationStep.ProjectionActivation);
    }

    private void LogEventObserverFailure(WorkflowActivationSlot slot, Exception error) =>
        logger?.LogWarning(error, "Event publication for definition {DefinitionId} slot {SlotName} committed; the publication observer did not refresh",
            slot.WorkflowDefinitionId, slot.SlotName);

    // ---- the old core's activation duties --------------------------------------------------------------------------

    private WorkflowTriggerBinding[] ScheduleClaims(EngineServingPlan plan, WorkflowExecutableIdentity identity,
        string activationId, DateTimeOffset createdAt) =>
        schedules.RequiresPublicationClaims
            ? plan.State.Schedules.All.Where(schedule => schedule.Workflow == identity.ArtifactId && schedule.Definition == identity.DefinitionId)
                .Select(schedule => EngineScheduleClaim.Create(identity, activationId, plan.SlotId, schedule, createdAt,
                    managed: schedules is RuntimeManagedScheduleActors))
                .ToArray()
            : [];

    private async ValueTask<WorkflowTriggerBinding[]> ReadPublicationClaimsAsync(string activationId, CancellationToken cancellationToken)
    {
        try
        {
            return (await triggerBindingStore.ListAllByActivationAsync(activationId, cancellationToken))
                .Where(binding => binding.Cardinality == TriggerCardinality.ReservationOnly).ToArray();
        }
        catch (NotSupportedException) when (!schedules.RequiresPublicationClaims && EventPublications is null)
        {
            // Legacy stores could support switching without exposing an activation-scoped binding query.
            return [];
        }
    }

    private (IReadOnlyDictionary<string, Elsa.Activities.TriggerStart> Starts, Elsa.Activities.ActivityFault? Refusal)
        CheckTriggerIndexes(Workflow workflow, string slotId) =>
        CheckTriggerIndexes(TriggerIndexes, workflow, serving.Slots
            .Where(slot => !StringComparer.Ordinal.Equals(slot.SlotId, slotId)).ToArray());

    private async ValueTask<Elsa.Activities.ActivityFault?> AdmitTriggersAsync(Workflow workflow, CancellationToken cancellationToken)
    {
        foreach (var index in TriggerIndexes)
            if (await index.AdmitAsync(DescribeTriggers(workflow, index.ActivityTypes), cancellationToken) is { } refusal)
                return refusal;
        return null;
    }

    internal static (IReadOnlyDictionary<string, Elsa.Activities.TriggerStart> Starts, Elsa.Activities.ActivityFault? Refusal)
        CheckTriggerIndexes(IEnumerable<Elsa.Activities.ITriggerIndex> indexes, Workflow workflow, IReadOnlyList<EngineServedSlot> servedSlots,
            Elsa.Activities.TriggerReach reach = Elsa.Activities.TriggerReach.Publish)
    {
        var starts = new Dictionary<string, Elsa.Activities.TriggerStart>(StringComparer.Ordinal);
        foreach (var index in indexes)
        {
            var candidates = DescribeTriggers(workflow, index.ActivityTypes, reach: reach);
            if (candidates.Count == 0) continue;
            var served = servedSlots.SelectMany(slot => DescribeTriggers(slot.Workflow, index.ActivityTypes, slot.PublishStarts, slot, reach)).ToArray();
            var check = index.Check(candidates, served);
            if (check.Refusals.FirstOrDefault() is { } refusal)
                return (starts, refusal);
            var entryNodes = candidates.Where(candidate => candidate.StartsRun).Select(candidate => candidate.ActivityId)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var (node, start) in check.Starts.Where(pair => pair.Value.Reach == reach))
                if (!entryNodes.Contains(node) || string.IsNullOrWhiteSpace(index.KeyPrefix) ||
                    !start.Key.StartsWith(index.KeyPrefix + ":", StringComparison.Ordinal) ||
                    start.Key.Length <= index.KeyPrefix.Length + 1 || !starts.TryAdd(node, start))
                    return (starts, new("trigger.index.invalid-start", $"Trigger index returned an invalid or duplicate start for '{node}'."));
        }

        return (starts, null);
    }

    private async ValueTask ApplyTriggerIndexesAsync(CancellationToken cancellationToken)
    {
        if (_appliedTriggerGeneration == serving.Generation) return;
        var generation = serving.Generation;
        var slots = serving.Slots.OrderBy(slot => slot.SlotId, StringComparer.Ordinal).ToArray();
        foreach (var index in TriggerIndexes)
        {
            var triggers = slots.SelectMany(slot => DescribeTriggers(slot.Workflow, index.ActivityTypes, slot.PublishStarts, slot)).ToArray();
            await index.ApplyAsync(triggers, generation, cancellationToken);
        }
        await serving.ApplyRecurrenceIndexesAsync(slots, generation, cancellationToken);
        _appliedTriggerGeneration = generation;
    }

    internal static IReadOnlyList<Elsa.Activities.ServedTrigger> DescribeTriggers(Workflow workflow, IReadOnlySet<string> activityTypes,
        IReadOnlyDictionary<string, Elsa.Activities.TriggerStart>? publishStarts = null, EngineServedSlot? slot = null,
        Elsa.Activities.TriggerReach reach = Elsa.Activities.TriggerReach.Publish)
    {
        var starts = (reach == Elsa.Activities.TriggerReach.Recurrence
            ? NativeStartTriggers.RecurrenceStartsOf(workflow.Root)
            : NativeStartTriggers.StartsOf(workflow.Root)).ToHashSet();
        var triggers = new List<Elsa.Activities.ServedTrigger>();
        foreach (var node in workflow.Nodes.Values.OrderBy(node => node.Id, StringComparer.Ordinal))
        {
            var activityType = node.DeclaredActivityType ?? node.Hosted?.Activity;
            if (activityType is null || !activityTypes.Contains(activityType)) continue;
            var literals = node.Inputs.Where(input => input.Value is LiteralBinding)
                .ToDictionary(input => input.Key, input => JsonSerializer.SerializeToElement(((LiteralBinding)input.Value).Value),
                    StringComparer.OrdinalIgnoreCase);
            var requestStart = slot?.RequestStarts?.GetValueOrDefault(node.Id);
            triggers.Add(new(workflow.Definition, workflow.Id, node.Id, activityType, literals,
                node.Inputs.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), starts.Contains(node),
                reach == Elsa.Activities.TriggerReach.Recurrence
                    ? slot?.RecurrenceStarts?.GetValueOrDefault(node.Id)
                    : requestStart ?? publishStarts?.GetValueOrDefault(node.Id),
                slot is not null && requestStart is not null ? ServedRequestStart.Token(slot, node.Id, requestStart) : null));
        }
        return triggers;
    }

    private async ValueTask PrepareProjectionsAsync(string activationId, IReadOnlyCollection<WorkflowTriggerBinding> claims,
        CancellationToken cancellationToken)
    {
        // The activation switch claims each logical schedule in the same transaction as the slot change.
        // These bindings stay out of stimulus routing.
        await triggerBindingStore.PrepareActivationAsync(activationId, claims, cancellationToken);
        if (recurringScheduleStore is not null)
            await recurringScheduleStore.PrepareActivationAsync(activationId, [], cancellationToken);
    }

    private async ValueTask<WorkflowExecutableSourceReference?> FindLiveReferenceAsync(WorkflowActivationSlot slot, CancellationToken cancellationToken) =>
        slot.ActiveActivationId is { } activationId &&
        await sourceReferenceStore.FindAsync(WorkflowActivationReferenceIdentity.Create(activationId), cancellationToken) is { DeletedAt: null } live
            ? live
            : null;

    private static WorkflowActivationResult? TryResolveSameArtifactNoOp(ActivationCandidate command, WorkflowExecutableSourceReference? activeReference,
        WorkflowActivationSlot slot)
    {
        if (slot.ActiveActivationId is null ||
            command.OwnershipIntent == WorkflowActivationOwnershipIntent.TakeOver && slot.Source is { } incumbent && !incumbent.IsSameOwnerAs(command.Source) ||
            activeReference is null ||
            !StringComparer.Ordinal.Equals(activeReference.ArtifactId, command.Identity.ArtifactId) ||
            !StringComparer.Ordinal.Equals(activeReference.TenantId, command.Reference.TenantId) ||
            !WorkflowExecutableSourceReferenceComparer.SameVersionAndSidecars(activeReference, command.Reference))
            return null;
        return new(true, WorkflowActivationOutcome.AlreadyActive, slot, activeReference);
    }

    private async ValueTask<WorkflowExecutableSourceReference> MintOrResumeSourceReferenceAsync(WorkflowExecutableSourceReference candidate, CancellationToken cancellationToken)
    {
        var existing = await sourceReferenceStore.FindAsync(candidate.SourceReferenceId, cancellationToken);
        if (existing is null)
        {
            try
            {
                await sourceReferenceStore.SaveAsync(candidate, cancellationToken);
                return candidate;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception saveFailure)
            {
                // Another attempt with the same deterministic id may have won between the read and the insert.
                existing = await sourceReferenceStore.FindAsync(candidate.SourceReferenceId, cancellationToken);
                if (existing is null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(saveFailure).Throw();
            }
        }

        // A retry keeps the first attempt's timestamps and must carry the same identity and source.
        var atOriginalTime = candidate with { CreatedAt = existing!.CreatedAt, PublishedAt = existing.PublishedAt };
        if (!WorkflowExecutableSourceReferenceComparer.SameIdentity(existing, atOriginalTime))
            throw new SourceReferenceResumeConflictException($"Source reference '{candidate.SourceReferenceId}' already belongs to a different activation payload.");
        if (existing.DeletedAt is null) return existing;
        if (!StringComparer.Ordinal.Equals(existing.DeletedReason, FailedRetireReason))
            throw new SourceReferenceResumeConflictException(
                $"Source reference '{candidate.SourceReferenceId}' was retired for '{existing.DeletedReason ?? "an unspecified reason"}' and cannot be resumed.");
        var restored = existing with { DeletedAt = null, DeletedReason = null };
        if (!await sourceReferenceStore.TryRestoreAsync(existing, restored, cancellationToken))
            throw new SourceReferenceResumeConflictException($"Source reference '{candidate.SourceReferenceId}' changed while its failed activation was being resumed.");
        return restored;
    }

    private ValueTask<WorkflowActivationResult> AbandonAsync(ActivationCandidate command, WorkflowExecutableSourceReference reference, EngineServingPlan plan,
        CancellationToken cancellationToken, Exception exception, WorkflowActivationStep failedStep)
    {
        if (!NotRequestedCancellation(exception, cancellationToken))
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw();
        return AbandonAsync(command, reference, plan,
            slot => new(false, WorkflowActivationOutcome.Failed, slot, Diagnostic: Truncate(SafeMessage(exception)), FailedStep: failedStep),
            $"failed at step {failedStep}", exception);
    }

    /// <summary>
    /// Discards the call's activation unless it serves (<see cref="IWorkflowActivationSwitch.TryDiscardAsync"/>). One that
    /// serves, because a switch committed before it threw, is left to the slot: when the slot names it, this host serves it
    /// and the call reports it activated.
    /// </summary>
    private async ValueTask<WorkflowActivationResult> AbandonAsync(ActivationCandidate command, WorkflowExecutableSourceReference reference,
        EngineServingPlan plan, Func<WorkflowActivationSlot, WorkflowActivationResult> failed, string reason, Exception? failure = null)
    {
        var definitionId = command.Identity.DefinitionId;
        bool discarded;
        try { discarded = await activationSwitch.TryDiscardAsync(reference, CancellationToken.None); }
        catch (Exception exception)
        {
            var compensationFailure = $"Candidate compensation failed: {SafeMessage(exception)}";
            var uncompensated = failed(await CurrentSlotAsync(definitionId, command.SlotName));
            return uncompensated with { Diagnostic = Truncate(Join(uncompensated.Diagnostic, compensationFailure)), CompensationDiagnostic = compensationFailure };
        }

        var slot = await CurrentSlotAsync(definitionId, command.SlotName);
        if (discarded)
        {
            if (failure is not null)
                logger?.LogWarning(failure, "Activation {ActivationId} of definition {DefinitionId} slot {SlotName} {Reason}; it was compensated",
                    command.ActivationId, definitionId, command.SlotName, reason);
            return failed(slot);
        }

        if (StringComparer.Ordinal.Equals(slot.ActiveActivationId, command.ActivationId))
        {
            RuntimeEventPublication? eventPublication;
            try { eventPublication = await ReadEventPublicationAsync(slot, CancellationToken.None); }
            catch (Exception error) when (EventPublications is not null)
            {
                return EventPublicationPending(slot, error);
            }
            try
            {
                await ServeAsync(plan, slot.Revision, CancellationToken.None, publication: eventPublication);
                await NotifyServingAsync(slot, plan.Served!.Workflow.Id);
                return await ApplyEventPublicationAsync(slot, eventPublication, CancellationToken.None) ??
                    new(true, WorkflowActivationOutcome.Activated, slot, await FindLiveReferenceAsync(slot, CancellationToken.None) ?? reference);
            }
            catch (Exception exception)
            {
                if (eventPublication is not null) return EventPublicationPending(slot, exception);
                logger?.LogError(exception, "Activation {ActivationId} of definition {DefinitionId} slot {SlotName} serves the slot but could not be served on this host",
                    command.ActivationId, definitionId, command.SlotName);
            }
        }

        var result = failed(slot);
        return result with { Diagnostic = Truncate(Join(result.Diagnostic, "The activation serves, so it was left to the slot rather than compensated.")) };
    }

    private async ValueTask RetireReferencesAsync(WorkflowActivationSlot slot, IEnumerable<string> activationIds)
    {
        foreach (var activationId in activationIds)
        {
            try
            {
                await sourceReferenceStore.RetireAsync(WorkflowActivationReferenceIdentity.Create(activationId), timeProvider.GetUtcNow(), ReplacedRetireReason, CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger?.LogError(exception, "The source reference of activation {ActivationId}, which no longer serves definition {DefinitionId} slot {SlotName}, could not be retired",
                    activationId, slot.WorkflowDefinitionId, slot.SlotName);
            }
        }
    }

    private async ValueTask<WorkflowActivationSlot> CurrentSlotAsync(string definitionId, string slotName)
    {
        try { return await authority.FindAsync(definitionId, slotName, CancellationToken.None) ?? EmptySlot(definitionId, slotName); }
        catch (Exception exception)
        {
            logger?.LogWarning(exception, "Could not read back activation slot {DefinitionId}/{SlotName} after failure", definitionId, slotName);
            return EmptySlot(definitionId, slotName);
        }
    }

    private WorkflowActivationSlot EmptySlot(string definitionId, string slotName) =>
        new(WorkflowActivationSlotIdentity.Create(definitionId, slotName), definitionId, slotName, null, null, 0, timeProvider.GetUtcNow());

    private static async ValueTask CaptureAsync(List<string> failures, string label, Func<ValueTask> step)
    {
        try { await step(); }
        catch (Exception exception) { failures.Add($"{label} failed: {SafeMessage(exception)}"); }
    }

    private static bool NotRequestedCancellation(Exception exception, CancellationToken cancellationToken) =>
        exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested;

    private static string Join(string? message, string? compensationFailure) =>
        message is null ? compensationFailure ?? string.Empty : compensationFailure is null ? message : $"{message} {compensationFailure}";

    private static string Truncate(string message) => message.Length <= MaximumDiagnosticLength ? message : message[..MaximumDiagnosticLength];

    private static string SafeMessage(Exception exception) => Truncate(string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message);

    /// <summary>The identity of a stored executable under the definition and version that <paramref name="reference"/> published it for.</summary>
    private static WorkflowExecutableIdentity PublishedIdentity(WorkflowExecutableIdentity stored, WorkflowExecutableSourceReference reference) => stored with
    {
        DefinitionId = reference.DefinitionId,
        DefinitionVersionId = reference.DefinitionVersionId,
        ArtifactVersion = reference.ArtifactVersion
    };

    /// <summary>An activation of <paramref name="Executable"/> for the definition <paramref name="Identity"/> names.</summary>
    private sealed record ActivationCandidate(WorkflowExecutableIdentity Identity, WorkflowExecutable Executable, WorkflowExecutableSourceReference Reference,
        string SlotName, string ActivationId, WorkflowActivationSource Source, long ExpectedRevision, WorkflowActivationOwnershipIntent OwnershipIntent);

    private sealed record DeactivationCandidate(string DefinitionId, string ArtifactId, WorkflowExecutable? Executable, string SlotName,
        WorkflowActivationSource Source, long ExpectedRevision);

    private sealed class SourceReferenceResumeConflictException(string message) : InvalidOperationException(message);
}
