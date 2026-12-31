using System.Text;
using System.Text.Json;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using static Elsa.Workflows.Runtime.Core.StandaloneTriggers.RuntimeScheduleControl;
using WorkflowActor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;

namespace Elsa.Workflows.Engine.Serving;

internal static class EngineScheduleAuthority
{
    // The workflow engine limits StartSpec.TypeData and SetHeader to 16 KiB of UTF-8.
    private const int MaxTypeDataBytes = 16 * 1024;
    // A payload with any other version is refused.
    private const int AuthorityVersion = 2;

    /// <summary>Builds a managed header from the selected committed control and immutable publication material.</summary>
    /// <returns>Null when the control has been released or its exact source or artifact no longer matches.</returns>
    internal static async ValueTask<ScheduleHeader?> BindAsync(RuntimeScheduleControl control, TriggerScope scope, BoundScope actors,
        IWorkflowExecutableSourceReferenceStore references, IWorkflowExecutableStore executables, EngineHostCapabilities capabilities,
        Func<Workflow, NativeSchedule[]> selectSchedules, WorkflowActivationStrategies strategies,
        IPersistenceAccessContextAccessor access, TimeProvider timeProvider,
        CancellationToken cancellationToken = default, Elsa.Activities.IActivityRegistry? activityRegistry = null,
        Func<WorkflowExecutable, PersistenceMode>? selectPersistenceMode = null)
    {
        RequireBoundScope(scope, actors);
        if (access.Current.RequireScope() != scope.Persistence)
            throw new InvalidOperationException("A schedule must read its source in the selected Runtime publication scope.");
        if (CanonicalScope(control.Scope) != CanonicalScope(scope) || control is not { Revision: > 0, Owner: { } owner } ||
            !MatchesClaim(control.ScheduleKey, control.DefinitionId, control.TriggerNode, owner)) return null;

        var source = await references.FindAsync(owner.SourceReferenceId, cancellationToken);
        if (source is not { Scope: WorkflowExecutableReferenceScope.Published } ||
            source.SourceReferenceId != owner.SourceReferenceId || source.ActivationId != owner.ActivationId || source.SlotId != owner.SlotId ||
            source.TenantId != control.Scope.TenantId || source.PublicationScope is { } publishedScope && publishedScope != scope.Persistence ||
            source.ArtifactId != owner.Executable.ArtifactId || source.DefinitionId != owner.Executable.DefinitionId ||
            source.DefinitionVersionId != owner.Executable.DefinitionVersionId || source.ArtifactVersion != owner.Executable.ArtifactVersion ||
            !source.IsLive(timeProvider.GetUtcNow())) return null;

        var executable = await executables.FindAsync(owner.Executable.ArtifactId, cancellationToken);
        if (executable is null || executable.Identity.ArtifactId != owner.Executable.ArtifactId ||
            executable.Identity.ArtifactHash != owner.Executable.ArtifactHash) return null;
        var workflow = NativeExecutableMapper.Map(executable, capabilities, control.DefinitionId,
            activityRegistry: activityRegistry);
        var schedule = selectSchedules(workflow).SingleOrDefault(item => item.Workflow == owner.Executable.ArtifactId &&
            item.Definition == control.DefinitionId && item.Node == control.TriggerNode && item.Key == control.ScheduleKey);
        if (schedule is null || owner.Continuity.Stimulus != EngineScheduleClaim.Stimulus(schedule)) return null;

        // An Ephemeral workflow cannot be published with a schedule. One that was published before the host's default became
        // Ephemeral keeps its schedule, and runs as Balanced.
        var mode = (selectPersistenceMode?.Invoke(executable) ?? executable.PersistenceMode) == PersistenceMode.Durable
            ? Modes.Durable : Modes.Balanced;
        var native = schedule.Start(mode) with { ExecutableSelection = workflow.ExecutableSelection };
        var start = JsonSerializer.Serialize(WorkflowActor.Start(native) with
        {
            Labels = WorkflowActor.PublishedLabels(native),
            ExclusiveKey = strategies.GetExclusiveKey(workflow, correlationId: null)
        });
        var authority = new Authority(AuthorityVersion, control.Scope, actors.Tenant, control.ScheduleKey, control.TriggerNode, owner, start);
        var header = new ScheduleHeader(new(schedule.Kind, schedule.Value), schedule.StartKey, control.Revision)
        {
            Authority = JsonSerializer.Serialize(authority),
            Continuity = owner.Continuity.Stamp,
            Cutover = owner.Continuity.FoundationActivatedAt.ToUnixTimeMilliseconds()
        };
        if (!FitsTypeData(JsonSerializer.Serialize(header)))
            throw new MetadataLimitExceeded(nameof(ScheduleHeader.Authority), MaxTypeDataBytes);
        return header;
    }

    /// <summary>Verifies the payload of a schedule job against this host's scope and tenant.</summary>
    /// <returns>Null when the job is malformed or its payload is not one that <see cref="BindAsync"/> wrote for them.</returns>
    internal static VerifiedScheduleOffer? ReadOffer(ScheduleOccurrence offer, TriggerScope scope, BoundScope actors)
    {
        if (offer.Tenant != actors.Tenant || !IsReference(offer.Schedule.Id) ||
            offer.TimerDeliveryId is not { Length: 65 } timer || timer[0] != '~' || timer.AsSpan(1).IndexOfAnyExcept("0123456789ABCDEF") >= 0 ||
            offer.ArmGeneration <= 0 || offer.DueAtUnixMilliseconds <= 0 || offer.DueAtUnixMilliseconds >= offer.OfferUntilUnixMilliseconds ||
            offer.OfferUntilUnixMilliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() ||
            offer.Authority is not { Length: > 0 } payload || !FitsTypeData(payload)) return null;

        try
        {
            if (JsonSerializer.Deserialize<Authority>(payload) is not
                    { Version: AuthorityVersion, Scope: { Persistence: not null } exactScope,
                      Owner: { Executable: { } executable } owner } authority ||
                CanonicalScope(exactScope) != CanonicalScope(scope) || authority.FoundationTenant != actors.Tenant ||
                !MatchesClaim(authority.ScheduleKey, executable.DefinitionId, authority.TriggerNode, owner) ||
                ReadPinnedStart(authority.PinnedStart, authority.FoundationTenant, executable, authority.TriggerNode, authority.ScheduleKey)
                    is not { Start: var start, Material: var material })
                return null;

            // The payload is read from stored JSON, where a missing member is null whatever its type says.
            if (owner.Continuity is not { } span || !IsReference(span.Stamp) || !IsReference(span.Stimulus) ||
                span.FoundationActivatedAt <= DateTimeOffset.UnixEpoch)
                return null;
            return new(new(exactScope, authority.ScheduleKey, offer.Schedule.Id, owner.SlotName, owner.ActivationId,
                owner.PublicationRevision, offer.ArmGeneration, timer, DateTimeOffset.FromUnixTimeMilliseconds(offer.DueAtUnixMilliseconds),
                DateTimeOffset.FromUnixTimeMilliseconds(offer.OfferUntilUnixMilliseconds), executable, authority.TriggerNode, authority.PinnedStart),
                span.Stamp, material, start);
        }
        catch (Exception invalid) when (invalid is JsonException or ArgumentException) { return null; }
    }

    internal static void RequireBoundScope(TriggerScope scope, BoundScope actors)
    {
        var tenant = scope.TenantId ?? PersistenceScope.DefaultValue;
        if (scope.Persistence.Value != tenant || actors.Tenant != tenant)
            throw new ArgumentException("The Runtime publication scope and workflow engine tenant must match.", nameof(scope));
    }

    private static bool MatchesClaim(string scheduleKey, string definition, string triggerNode, RuntimeScheduleControlOwner owner) =>
        !string.IsNullOrWhiteSpace(definition) && !string.IsNullOrWhiteSpace(triggerNode) &&
        scheduleKey == $"schedule:{definition}:{triggerNode}" &&
        owner.Executable is { } executable && executable.DefinitionId == definition &&
        !string.IsNullOrWhiteSpace(executable.ArtifactId) && !string.IsNullOrWhiteSpace(executable.ArtifactHash) &&
        !string.IsNullOrWhiteSpace(executable.DefinitionVersionId) && !string.IsNullOrWhiteSpace(executable.ArtifactVersion) &&
        !string.IsNullOrWhiteSpace(owner.SlotName) && !string.IsNullOrWhiteSpace(owner.ActivationId) &&
        owner.PublicationRevision > 0 && owner.SlotId == WorkflowActivationSlotIdentity.Create(definition, owner.SlotName) &&
        owner.SourceReferenceId == WorkflowActivationReferenceIdentity.Create(owner.ActivationId);

    // Verify the pinned start structurally and retain the original bytes for immutable receipt replay.
    internal static (StartSpec Start, WorkflowExecutableIdentity Material)? ReadPinnedStart(string? pinned, string tenant,
        WorkflowExecutableIdentity executable, string triggerNode, string scheduleKey)
    {
        if (pinned is not { Length: > 0 } || !FitsTypeData(pinned) ||
            JsonSerializer.Deserialize<StartSpec>(pinned) is not
                { Type: WorkflowActor.ActorType, TypeData.Length: > 0, Input: { } input, Ephemeral: false, History: History.Full } start)
            return null;
        using var typeData = JsonDocument.Parse(start.TypeData);
        var header = typeData.RootElement;
        if (header.ValueKind != JsonValueKind.Object ||
            header.TryGetProperty("Version", out var version) && version.ValueKind != JsonValueKind.Null ||
            header.TryGetProperty("Ephemeral", out var ephemeral) && ephemeral.ValueKind != JsonValueKind.False)
            return null;
        if (!header.TryGetProperty("ExecutableSelection", out var selection) || selection.ValueKind != JsonValueKind.String ||
            NativeExecutableMapper.ReadMaterialSelection(selection.GetString(), executable.ArtifactId) is not { } material ||
            material.ArtifactHash != executable.ArtifactHash) return null;
        var run = WorkflowActor.DescribeRun(new(default, start.Type, tenant, ActorStatus.Running,
            null, null, null, start.TypeData, new Dictionary<string, string>()));
        var matches = run is { Model: NativeExecutionModel.ModelKey, StartedAt: null, Suspended: false, SubStatus: null, History: History.Full } &&
            run.Workflow == executable.ArtifactId && run.Definition == executable.DefinitionId &&
            JsonSerializer.Deserialize<NativeStart>(input) is
                { Input: null, Trigger: System.Text.Json.Nodes.JsonValue key, Mode: Modes.Balanced or Modes.Durable } native &&
            native.TriggerNode == triggerNode && key.TryGetValue<string>(out var value) && value == scheduleKey;
        return matches ? (start, material) : null;
    }

    private static bool FitsTypeData(string json) => json.Length <= MaxTypeDataBytes && Encoding.UTF8.GetByteCount(json) <= MaxTypeDataBytes;

    internal static bool IsReference(string? value) =>
        value is { Length: 64 } && value.AsSpan().IndexOfAnyExcept("0123456789ABCDEF") < 0;

    private sealed record Authority(int Version, TriggerScope Scope, string FoundationTenant, string ScheduleKey, string TriggerNode,
        RuntimeScheduleControlOwner Owner, string PinnedStart);
}

/// <summary>A schedule job whose payload was verified.</summary>
/// <param name="Occurrence">The occurrence the job offers to the Runtime store.</param>
/// <param name="Continuity">The stamp of the publication span that owns the schedule.</param>
/// <param name="Material">The executable that the pinned start names.</param>
/// <param name="Start">The pinned start.</param>
internal sealed record VerifiedScheduleOffer(RuntimeScheduleOccurrence Occurrence, string Continuity, WorkflowExecutableIdentity Material,
    StartSpec Start)
{
    /// <summary>The occurrence with the partition group that <paramref name="selectGroup"/> gives its start.</summary>
    internal RuntimeScheduleOccurrence Place(Func<StartSpec, int> selectGroup) => Occurrence with { Group = selectGroup(Start) };
}

internal delegate ValueTask<RuntimeScheduleAttemptOutcome> AcceptScheduleOccurrence(RuntimeScheduleOccurrence occurrence,
    WorkflowExecutableIdentity material, DateTimeOffset attemptDeadline,
    Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock, CancellationToken cancellationToken);

internal delegate ValueTask<RuntimeScheduleAttemptOutcome> HandoffScheduleOccurrence(ScheduleOccurrence job,
    RuntimeScheduleOccurrence origin, string continuity, DateTimeOffset attemptDeadline,
    Func<CancellationToken, ValueTask<DateTimeOffset>> readScheduleClock, CancellationToken cancellationToken);

/// <summary>Bridges authenticated managed schedule jobs to the scoped Runtime occurrence transaction.</summary>
internal sealed class EngineScheduleOccurrenceAcceptor : IScheduleOccurrenceAcceptor
{
    private readonly TriggerScope _scope;
    private readonly BoundScope _actors;
    private readonly Func<CancellationToken, ValueTask<long>> _readScheduleClock;
    private readonly Func<StartSpec, int> _selectGroup;
    private readonly AcceptScheduleOccurrence _accept;
    private readonly HandoffScheduleOccurrence? _handoff;

    internal EngineScheduleOccurrenceAcceptor(TriggerScope scope, BoundScope actors, Func<CancellationToken, ValueTask<long>> readScheduleClock,
        Func<StartSpec, int> selectGroup, AcceptScheduleOccurrence accept, HandoffScheduleOccurrence? handoff = null)
    {
        EngineScheduleAuthority.RequireBoundScope(scope, actors);
        _scope = scope;
        _actors = actors;
        _readScheduleClock = readScheduleClock ?? throw new ArgumentNullException(nameof(readScheduleClock));
        _selectGroup = selectGroup;
        _accept = accept ?? throw new ArgumentNullException(nameof(accept));
        _handoff = handoff;
    }

    public ValueTask<bool> TryAcceptAsync(ScheduleOccurrence occurrence, CancellationToken cancellationToken = default) =>
        TryAcceptAttemptAsync(occurrence, occurrence.OfferUntilUnixMilliseconds, cancellationToken);

    public async ValueTask<bool> TryAcceptAttemptAsync(ScheduleOccurrence occurrence, long attemptDeadline, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (attemptDeadline < occurrence.OfferUntilUnixMilliseconds || attemptDeadline > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() ||
            EngineScheduleAuthority.ReadOffer(occurrence, _scope, _actors) is not { } verified)
            return false;
        var deadline = DateTimeOffset.FromUnixTimeMilliseconds(attemptDeadline);
        var offered = verified.Place(_selectGroup);
        var outcome = await _accept(offered, verified.Material, deadline, ReadClockAsync, cancellationToken);
        if (outcome == RuntimeScheduleAttemptOutcome.Refused && _handoff is not null)
            outcome = await _handoff(occurrence, offered, verified.Continuity, deadline, ReadClockAsync, cancellationToken);
        return outcome switch
        {
            RuntimeScheduleAttemptOutcome.Accepted => true,
            RuntimeScheduleAttemptOutcome.Refused => false,
            RuntimeScheduleAttemptOutcome.Retry => throw new TimeoutException("The managed schedule attempt did not settle the occurrence."),
            _ => throw new InvalidOperationException("The Runtime store returned an unknown schedule attempt outcome.")
        };
    }

    private async ValueTask<DateTimeOffset> ReadClockAsync(CancellationToken cancellationToken) =>
        DateTimeOffset.FromUnixTimeMilliseconds(await _readScheduleClock(cancellationToken));
}
