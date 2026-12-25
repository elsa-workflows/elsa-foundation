using Elsa.Activities;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Diagnostics;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Native;
using Kernel.WorkflowActor;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>What one activation slot serves on a kernel host: the Native workflow its activation maps to.</summary>
/// <param name="SlotId">The slot (<c>WorkflowActivationSlotIdentity</c>).</param>
/// <param name="Revision">The slot's revision when its workflow began to serve; schedules are set at it.</param>
public sealed record KernelServedSlot(string SlotId, string DefinitionId, string SlotName, string ActivationId, Workflow Workflow, long Revision)
{
    internal WorkflowPublishedStart? RequestPublication { get; init; }
    internal string RequestStartMode { get; init; } = Modes.Balanced;
    internal IReadOnlyDictionary<string, TriggerStart>? PublishStarts { get; init; }
    internal IReadOnlyDictionary<string, TriggerStart>? RequestStarts { get; init; }
    internal IReadOnlyDictionary<string, TriggerStart>? RecurrenceStarts { get; init; }

    internal bool IsNamedBy(WorkflowActivationSlot? stored) =>
        stored is not null && stored.SlotId == SlotId && stored.ActiveActivationId == ActivationId && stored.Revision == Revision;
}

/// <summary>
/// What a kernel host serves, a host singleton the shells share (definitions on the kernel, "The serving set and versions"):
/// <list type="bullet">
/// <item><see cref="Registry"/>: every workflow that may still run, the ones the slots serve and the ones instances started
/// on. A republish adds; nothing is removed here, since instances keep the artifact they started on.</item>
/// <item>The serving set (<see cref="Slots"/>): the workflow each active slot serves. Routes and schedules are built over it
/// only, so a republished definition replaces its route and its schedule's run instead of conflicting with its previous
/// version.</item>
/// <item>Request bindings and <see cref="Schedules"/> belong to the serving set and are rebuilt when it changes.</item>
/// </list>
/// Coordinators change it one at a time, also when several shells each compose one over it (<see cref="RunAsync{T}"/>):
/// each checks its change against the serving set it changes. Turns and installed trigger indexes read it.
/// </summary>
public sealed class KernelServing
{
    /// <summary>The slot a publication serves unless it names another.</summary>
    public const string DefaultSlotName = "default";

    private readonly IReadOnlyList<ITriggerIndex> _requestIndexes;
    private readonly IReadOnlyList<ITriggerIndex> _recurrenceIndexes;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private volatile ServingState _state;

    /// <param name="capabilities">
    /// What the host's foundation runs (<see cref="KernelHostCapabilities"/>); a workflow that needs what it lacks is refused
    /// where it is mapped. All of it by default.
    /// </param>
    /// <param name="publicationScope">The ordinary persistence scope this registry serves when bound to a single tenant.</param>
    public KernelServing(KernelHostCapabilities? capabilities = null, PersistenceScope? publicationScope = null)
        : this(capabilities, publicationScope, []) { }

    internal KernelServing(KernelHostCapabilities? capabilities,
        PersistenceScope? publicationScope, IReadOnlyList<ITriggerIndex> requestIndexes,
        IReadOnlyList<ITriggerIndex>? recurrenceIndexes = null)
    {
        _requestIndexes = requestIndexes;
        _recurrenceIndexes = recurrenceIndexes ?? [];
        PublicationScope = publicationScope;
        Capabilities = capabilities ?? KernelHostCapabilities.All;
        _state = Build(new Dictionary<string, KernelServedSlot>(StringComparer.Ordinal));
    }

    internal PersistenceScope? PublicationScope { get; }

    internal bool ProtectsRequestStarts { get; init; }

    internal Func<Task>? PrepareExpressionAdmission { get; init; }

    public WorkflowRegistry Registry { get; } = new();

    internal Func<IReadOnlyList<KernelServedSlot>, IReadOnlyDictionary<string, IReadOnlyDictionary<string, TriggerStart>>>?
        PrototypeRequestStarts { get; set; }

    internal Func<Workflow, NativeSchedule[]>? PrototypeScheduleStarts { get; set; }

    public NativeSchedules Schedules => _state.Schedules;

    public IReadOnlyCollection<KernelServedSlot> Slots => [.. _state.Slots.Values];

    public KernelServedSlot? Find(string slotId) => _state.Slots.GetValueOrDefault(slotId);

    internal (KernelServedSlot Slot, string Node)? ResolveRequestStart(string token, string key)
    {
        var snapshot = _state;
        foreach (var slot in snapshot.Slots.Values)
        {
            if (slot.RequestStarts is not { } starts) continue;
            foreach (var (node, start) in starts)
                if (start.Key == key && StringComparer.Ordinal.Equals(token, ServedRequestStart.Token(slot, node, start)))
                    return (slot, node);
        }
        return null;
    }

    private long _generation;

    /// <summary>The served snapshot's generation: it moves whenever the served slots are replaced.</summary>
    internal long Generation => Interlocked.Read(ref _generation);

    /// <summary>
    /// What serves a definition now, for a step that names it (<see cref="NativeExecutionOptions.ServedWorkflow"/>): the one
    /// executable its slots serve, however many slots there are. A definition no slot serves, or whose slots serve different
    /// executables, is refused, the default slot among them or not. Publication pins a fixed id by the same rule (spec 1255 FR-004).
    /// </summary>
    public ServedDefinition ServedWorkflow(string definition)
    {
        var serving = _state.Slots.Values.Where(slot => slot.DefinitionId == definition).Select(slot => slot.Workflow)
            .DistinctBy(workflow => workflow.Id).ToArray();
        return serving switch
        {
            [var workflow] => ServedDefinition.By(workflow),
            [] when definition.Length == 0 => Refuse(WorkflowTargetFault.NoId()),
            [] => Refuse(WorkflowTargetFault.NotPublished(definition)),
            _ => Refuse(WorkflowTargetFault.Ambiguous(definition))
        };

        static ServedDefinition Refuse(string message) => ServedDefinition.Refused(new(WorkflowTargetFault.Code, message));
    }

    internal bool IsHostWorkflow(string workflow, string definition) => FindHostWorkflow(workflow, definition) is not null;

    internal Workflow? FindHostWorkflow(string workflow, string definition) =>
        _state.Slots.GetValueOrDefault("host:" + workflow) is { } host && host.Workflow.Definition == definition &&
        host.Workflow.ExecutableSelection is null && Registry.TryGet(workflow, out var registered) && ReferenceEquals(registered, host.Workflow)
            ? host.Workflow : null;

    /// <summary>What the host's foundation runs, which the coordinator maps executables against.</summary>
    public KernelHostCapabilities Capabilities { get; }

    /// <summary>
    /// Serves a workflow the host defines itself, beside the publications: its routes join the route table, checked against
    /// the serving set as a publication's are. It is not a publication, so nothing deactivates it; the host serves it again
    /// after a restart.
    /// </summary>
    /// <exception cref="InvalidOperationException">Its routes or schedules conflict with what serves, or the host refuses it.</exception>
    public async ValueTask ServeHostWorkflowAsync(Workflow workflow, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        var slotId = "host:" + workflow.Id;
        await RunAsync(async () =>
        {
            // Revision zero identifies host ownership, not a particular installation of the workflow.
            var activation = Guid.NewGuid().ToString("N");
            Apply(Plan(slotId, new KernelServedSlot(slotId, workflow.Definition, "host", activation, workflow, 0)));
            foreach (var index in _requestIndexes)
                await index.ApplyAsync(Slots.SelectMany(slot => KernelActivationCoordinator.DescribeTriggers(
                    slot.Workflow, index.ActivityTypes, slot.PublishStarts, slot)).ToArray(), Generation, cancellationToken);
            return true;
        }, cancellationToken);
    }

    /// <summary>Runs one coordinator's change to what serves: its check, its slot move and its serving, while no other runs.</summary>
    internal async ValueTask<T> RunAsync<T>(Func<ValueTask<T>> change, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try { return await change(); }
        finally { _turn.Release(); }
    }

    /// <summary>
    /// The recurring start triggers <paramref name="workflow"/> serves: read off the serving set's table when it serves, else
    /// off a table built over it alone (a slot this host does not serve, as after a restart). One whose triggers the model
    /// refuses has none.
    /// </summary>
    internal NativeSchedule[] SchedulesOf(Workflow workflow)
    {
        var snapshot = _state;
        var served = snapshot.Schedules.All.Where(schedule => schedule.Workflow == workflow.Id && schedule.Definition == workflow.Definition).ToArray();
        if (served.Length > 0 || snapshot.Slots.Values.Any(slot => slot.Workflow.Id == workflow.Id && slot.DefinitionId == workflow.Definition))
            return served;
        try
        {
            return _recurrenceIndexes.Count == 0
                ? PrototypeScheduleStarts?.Invoke(workflow) ?? []
                : [.. ToSchedules(workflow, CheckRecurrences(workflow, []))];
        }
        catch (Exception refusal) when (refusal is ArgumentException or ServedTriggerConflictException) { return []; }
    }

    /// <summary>
    /// The serving state with <paramref name="slotId"/> serving <paramref name="served"/>, or nothing when it is null. Building it
    /// checks its routes and schedules: a conflicting route or a route template the module
    /// refuses, or a recurring trigger it refuses (<see cref="NativeScheduleException"/>), throws, and nothing changes.
    /// </summary>
    internal KernelServingPlan Plan(string slotId, KernelServedSlot? served)
    {
        var slots = new Dictionary<string, KernelServedSlot>(_state.Slots, StringComparer.Ordinal);
        var previous = slots.GetValueOrDefault(slotId);
        if (served is null) slots.Remove(slotId);
        else slots[slotId] = served;
        return new(slotId, previous, served, Build(slots));
    }

    /// <summary>Serves <paramref name="plan"/>: its workflow joins the registry, and its slots, routes and schedules replace the current ones.</summary>
    internal void Apply(KernelServingPlan plan)
    {
        lock (_lock)
        {
            if (plan.Served is { } served) Registry.Add(served.Workflow);
            _state = plan.State;
            Interlocked.Increment(ref _generation);
        }
    }

    internal ServingState PlanPeerPublications(IEnumerable<KernelServedSlot> publications)
    {
        // Host-owned workflows have no publication revision and remain installed on this node.
        var slots = _state.Slots.Values.Where(slot => slot.Revision == 0).Concat(publications);
        return Build(slots.ToDictionary(slot => slot.SlotId, StringComparer.Ordinal));
    }

    internal void ApplyPeerPublications(ServingState state)
    {
        lock (_lock)
        {
            foreach (var slot in state.Slots.Values)
                if (!_state.Slots.TryGetValue(slot.SlotId, out var previous) || previous.Workflow != slot.Workflow)
                    Registry.Add(slot.Workflow);
            // Keep prior artifacts in the registry for actors that have already admitted them.
            _state = state;
            Interlocked.Increment(ref _generation);
        }
    }

    private ServingState Build(Dictionary<string, KernelServedSlot> slots)
    {
        var ordered = slots.Values.OrderBy(slot => slot.SlotId, StringComparer.Ordinal).ToArray();
        var prototype = PrototypeRequestStarts?.Invoke(ordered);
        if (_requestIndexes.Count > 0 || prototype is not null)
        {
            // Retained slots need a route projection without running fresh publication admission again.
            foreach (var slot in ordered)
            {
                var (requests, refusal) = KernelActivationCoordinator.CheckTriggerIndexes(_requestIndexes, slot.Workflow,
                    ordered.Where(other => other.SlotId != slot.SlotId).ToArray(), TriggerReach.Request);
                if (refusal is not null) throw new ServedTriggerConflictException(refusal.Message);
                if (prototype?.GetValueOrDefault(slot.SlotId) is { } fixtureStarts)
                    requests = requests.Concat(fixtureStarts).ToDictionary(StringComparer.Ordinal);
                slots[slot.SlotId] = slot with { RequestStarts = requests };
            }
        }
        if (_recurrenceIndexes.Count == 0)
            return new(slots, new NativeSchedules(ordered.Select(slot => slot.Workflow)
                .DistinctBy(workflow => (workflow.Id, workflow.Definition))
                .SelectMany(workflow => PrototypeScheduleStarts?.Invoke(workflow) ?? [])));

        // First project each slot on its own. The module then sees the exact start metadata for its peer checks.
        var projected = ordered.Select(slot => slots[slot.SlotId] with
            { RecurrenceStarts = CheckRecurrences(slot.Workflow, []) }).ToArray();
        foreach (var slot in projected)
        {
            var peers = projected.Where(other => other.SlotId != slot.SlotId).ToArray();
            slots[slot.SlotId] = slot with { RecurrenceStarts = CheckRecurrences(slot.Workflow, peers) };
        }

        return new(slots, new NativeSchedules(slots.Values.SelectMany(slot => ToSchedules(slot.Workflow, slot.RecurrenceStarts!))));
    }

    internal async ValueTask ApplyRecurrenceIndexesAsync(IReadOnlyList<KernelServedSlot> slots, long generation,
        CancellationToken cancellationToken)
    {
        foreach (var index in _recurrenceIndexes)
        {
            var triggers = slots.SelectMany(slot => KernelActivationCoordinator.DescribeTriggers(
                slot.Workflow, index.ActivityTypes, slot: slot, reach: TriggerReach.Recurrence)).ToArray();
            await index.ApplyAsync(triggers, generation, cancellationToken);
        }
    }

    internal bool OwnsRecurringTrigger(string activityType) =>
        _recurrenceIndexes.Any(index => index.ActivityTypes.Contains(activityType));

    internal void ValidateRecurringPlacement(WorkflowExecutable executable, IActivityRegistry? registry)
    {
        if (!_recurrenceIndexes.Any(index => executable.Nodes.Any(node => index.ActivityTypes.Contains(node.ActivityType))))
            return;

        var workflow = NativeExecutableMapper.Map(executable, Capabilities, definition: null, activityRegistry: registry);
        foreach (var index in _recurrenceIndexes)
        {
            var triggers = KernelActivationCoordinator.DescribeTriggers(workflow, index.ActivityTypes, reach: TriggerReach.Recurrence);
            foreach (var trigger in triggers)
            {
                if (index.Check([trigger], []).Refusals.FirstOrDefault() is not { } refusal)
                    continue;
                if (!trigger.StartsRun && NativeStartTriggers.BlockingRecurrenceComposite(workflow, workflow.Nodes[trigger.ActivityId]) is { } composite)
                    throw new WorkflowTriggerPreflightException(executable.Identity.ArtifactId, trigger.ActivityId, trigger.Type,
                        [index.KeyPrefix], composite.Id, executable.NodesById[composite.Id].Structure?.Kind, refusal.Message);
                throw new ArgumentException(refusal.Message, nameof(executable));
            }
        }
    }

    internal IReadOnlyDictionary<string, TriggerStart> CheckRecurrences(Workflow workflow, IReadOnlyList<KernelServedSlot> peers)
    {
        var (starts, refusal) = KernelActivationCoordinator.CheckTriggerIndexes(_recurrenceIndexes, workflow, peers, TriggerReach.Recurrence);
        if (refusal is not null) throw new ServedTriggerConflictException(refusal.Message);
        return starts;
    }

    private static IEnumerable<NativeSchedule> ToSchedules(Workflow workflow, IReadOnlyDictionary<string, TriggerStart> starts)
    {
        foreach (var (node, start) in starts)
        {
            var schedule = start.Recurrence switch
            {
                Recurrence.Interval interval => new NativeSchedule(workflow.Id, node, NativeSchedule.Interval, System.Xml.XmlConvert.ToString(interval.Duration)),
                Recurrence.Cron cron => new NativeSchedule(workflow.Id, node, NativeSchedule.Cron, cron.Expression),
                _ => throw new ServedTriggerConflictException($"The recurring start '{node}' has no supported recurrence.")
            };
            yield return schedule with { Definition = workflow.Definition, IndexedStartKey = start.Key };
        }
    }
}

internal sealed record ServingState(IReadOnlyDictionary<string, KernelServedSlot> Slots, NativeSchedules Schedules);

/// <summary>A change to the serving set, checked: the slot, what it served before, what it serves after, and the state that results.</summary>
internal sealed record KernelServingPlan(string SlotId, KernelServedSlot? Previous, KernelServedSlot? Served, ServingState State);

internal sealed class ServedTriggerConflictException(string message) : InvalidOperationException(message);
