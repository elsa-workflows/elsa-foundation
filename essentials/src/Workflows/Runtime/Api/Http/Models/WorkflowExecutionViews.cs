using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Values;

namespace Elsa.Workflows.Runtime.Api.Models;

/// <summary>
/// A page of the Runs list. It can hold fewer runs than asked for, or none, while <paramref name="HasNext"/> says that more
/// follow: a request reads a bounded number of runs, and some do not match or are hidden from the caller.
/// </summary>
public sealed record WorkflowInstanceListView(
    IReadOnlyCollection<WorkflowInstanceSummaryView> Items,
    string? NextCursor,
    bool HasNext,
    int Count);

/// <summary>
/// One run in the Runs list or at the head of its details. <paramref name="ActivityCount"/> and <paramref name="IncidentCount"/>
/// are null when the host does not count them for its run summaries (a kernel host), so a client never reads a missing count as 0.
/// </summary>
public sealed record WorkflowInstanceSummaryView(
    string WorkflowExecutionId,
    string ArtifactId,
    string DefinitionId,
    string DefinitionVersionId,
    string ArtifactVersion,
    string ArtifactHash,
    string Status,
    string RunKind,
    string? SubStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? CompletedAt,
    string? CorrelationId,
    string? ParentWorkflowExecutionId,
    string? TenantId,
    long? ActivityCount,
    int? IncidentCount,
    string? SourceReferenceId = null,
    string? PublicationId = null,
    string? SlotId = null,
    string? SourceKind = null,
    string? SourceId = null,
    string? SourceVersion = null)
{
    /// <summary>Current committed instance name, disclosed under the existing identity permission.</summary>
    public string? InstanceName { get; init; }

    public int? ActiveIncidentCount { get; init; }
    public int? BlockingIncidentCount { get; init; }

    /// <summary>A display hint for the caller's run actions. Hosts that do not project it omit the value.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CanManage { get; init; }

    public static WorkflowInstanceSummaryView From(
        WorkflowExecutionState state,
        long? activityCount = null,
        int? incidentCount = null,
        bool canInspectSensitiveValues = false) =>
        From(state, activityCount, incidentCount, canInspectSensitiveValues, incidentHealth: null);

    public static WorkflowInstanceSummaryView From(
        WorkflowExecutionState state,
        long? activityCount,
        int? incidentCount,
        bool canInspectSensitiveValues,
        IncidentHealthCounts? incidentHealth) =>
        new(
            state.WorkflowExecutionId,
            state.PinnedExecutable.ArtifactId,
            state.PinnedSource?.DefinitionId ?? state.PinnedExecutable.DefinitionId,
            state.PinnedSource?.DefinitionVersionId ?? state.PinnedExecutable.DefinitionVersionId,
            state.PinnedSource?.ArtifactVersion ?? state.PinnedExecutable.ArtifactVersion,
            state.PinnedExecutable.ArtifactHash,
            state.Status.ToString(),
            state.RunKind.ToString(),
            state.SubStatus,
            state.CreatedAt,
            state.StartedAt,
            state.UpdatedAt,
            state.CompletedAt,
            canInspectSensitiveValues ? state.CorrelationId : null,
            state.ParentWorkflowExecutionId,
            state.TenantId,
            activityCount,
            incidentCount,
            state.PinnedSource?.SourceReferenceId,
            state.PinnedSource?.PublicationId,
            state.PinnedSource?.SlotId,
            state.PinnedSource?.SourceKind,
            state.PinnedSource?.SourceId,
            state.PinnedSource?.SourceVersion)
        {
            InstanceName = canInspectSensitiveValues ? state.SystemMetadata.GetValueOrDefault(RuntimeMetadataKeys.InstanceName) : null,
            ActiveIncidentCount = incidentHealth?.Active,
            BlockingIncidentCount = incidentHealth?.Blocking
        };
}

/// <summary>
/// Instance detail read model. Beyond the per-instance projections it also surfaces the run's
/// <paramref name="PersistenceMode"/> (<c>Durable</c>, <c>Balanced</c> or <c>Ephemeral</c>) and the
/// <paramref name="InspectionGranularity"/> that mode implies (<c>activity-level</c> vs <c>boundary-level</c>). They let
/// an inspection consumer know whether per-activity evidence is exact or folded to a commit boundary, rather than
/// assuming activity-level fidelity. Both facts are omitted when the effective mode cannot be established.
/// </summary>
public sealed record WorkflowInstanceDetailsView(
    WorkflowInstanceSummaryView Instance,
    IReadOnlyCollection<ActivityExecutionInspectionSummaryView> Activities,
    IReadOnlyCollection<IncidentStateView> Incidents,
    [property: JsonConverter(typeof(WorkflowOutputsJsonConverter))] IReadOnlyDictionary<string, WorkflowOutputView> Outputs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PersistenceMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InspectionGranularity = null,
    string? ActivityNextContinuationToken = null,
    WorkflowInstancePermissionsView? Permissions = null,
    // Spec 1229 FR-009: omitted while 0, so a run without lost updates reads as before; clients read a missing count as 0.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long LostUpdateWarningCount = 0)
{
    /// <summary>The activity timeline loads separately through the activity browse operation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ActivitiesDeferred { get; init; }

    /// <summary>
    /// Spec 1266: the current value of each workflow variable, as the run's last commit holds it, ordered by name.
    /// Absent when the host does not read current values or cannot read them for this run; never an empty stand-in.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorkflowVariableView>? Variables { get; init; }
}

/// <summary>
/// A workflow variable's current value on the instance details view (spec 1266). <see cref="Presence"/> is
/// <c>present</c>, <c>null</c> (it holds JSON <c>null</c>) or <c>absent</c> (it holds nothing). A redacted variable
/// carries its key, name and <see cref="RedactionReason"/>, never its value or presence.
/// </summary>
public sealed record WorkflowVariableView(
    string Key,
    string Name,
    JsonElement? Value,
    string? Presence,
    bool IsRedacted,
    string? RedactionReason)
{
    public const string Present = "present";
    public const string Null = "null";
    public const string Absent = "absent";

    /// <summary>
    /// The view of one variable for a reader: redacted without the sensitive-inspect permission (the outputs' rule), and
    /// redacted for every reader when its declared policy hides its value (<see cref="ValueProtectionPolicy.HidesValue"/>).
    /// </summary>
    public static WorkflowVariableView From(string key, string name, ValueEnvelope value, bool canInspectSensitiveValues)
    {
        if (value.Policy.HidesValue() || value.Presence == ValuePresence.Withheld)
            return new(key, name, null, null, true, "The variable is sensitive.");
        if (!canInspectSensitiveValues)
            return new(key, name, null, null, true, "Caller is not authorized to inspect sensitive values.");
        return value.Presence switch
        {
            ValuePresence.Present when value.ExternalReference is { } stored =>
                new(key, name, null, null, true, $"Storage driver '{stored.StorageProfile}' cannot read the value."),
            ValuePresence.Present => new(key, name, value.InlineValue, Present, false, null),
            ValuePresence.ExplicitNull => new(key, name, null, Null, false, null),
            _ => new(key, name, null, Absent, false, null)
        };
    }
}

/// <summary>
/// A named workflow output on the instance details view (#254 Seam R1): the durably captured value a
/// <c>SetOutput</c> leaf assigned, projected read-only from the instance's <c>output:</c>-prefixed durable
/// values. When the configured <c>IRuntimePayloadCapturePolicy</c> declines to expose the payload (including
/// sensitive-marked values), the output surfaces as an explicit redacted marker — the name is present,
/// <see cref="IsRedacted"/> is true, <see cref="Value"/> is null, and <see cref="RedactionReason"/> carries the
/// policy's reason — never silently absent.
/// </summary>
public sealed record WorkflowOutputView(
    JsonElement? Value,
    bool IsRedacted,
    string? RedactionReason,
    DateTimeOffset CapturedAt)
{
    public string? CaptureMode { get; init; }

    public static WorkflowOutputView From(WorkflowOutputProjection projection) =>
        new(projection.Value, projection.IsRedacted, projection.RedactionReason, projection.CapturedAt) { CaptureMode = projection.CaptureMode?.ToString() };

    /// <summary>
    /// Spec 1249 (provisional): <c>true</c> when the plain format was asked for and this output's snapshot is truncated
    /// or redacted, so <see cref="Value"/> is null; absent otherwise.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? SnapshotIncomplete { get; init; }

    /// <summary>
    /// Spec 1249 (provisional): the output's name, repeated on each entry with the plain format so a client that walks
    /// the entries without their keys can still tell them apart; absent otherwise.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    /// <summary>
    /// Spec 1249 (provisional): the output with a diagnostic snapshot replaced by its plain value, or marked
    /// <see cref="SnapshotIncomplete"/> when the snapshot is not complete. Redacted and full-payload outputs are unchanged.
    /// </summary>
    public static WorkflowOutputView Plain(WorkflowOutputProjection projection)
    {
        var view = From(projection);
        if (projection.IsRedacted || projection.Value is not { } tree || projection.CaptureMode != RuntimePayloadCaptureMode.DiagnosticSnapshot)
            return view;
        return Services.DiagnosticSnapshotPlainJson.TryConvert(tree, out var plain)
            ? view with { Value = plain }
            : view with { Value = null, SnapshotIncomplete = true };
    }

    public static WorkflowOutputView Redacted(DateTimeOffset capturedAt) =>
        new(null, true, "Caller is not authorized to inspect sensitive values.", capturedAt);
}

public sealed record ActivityExecutionInspectionView(
    string ActivityExecutionId,
    string WorkflowExecutionId,
    string ExecutableNodeId,
    string AuthoredActivityId,
    string ActivityType,
    string ActivityTypeVersion,
    string Status,
    string? SubStatus,
    long ExecutionSequence,
    DateTimeOffset ScheduledAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? FirstCheckpointId,
    string? LastCheckpointId,
    DateTimeOffset? LastCommittedAt,
    ActivitySchedulingProvenanceView Provenance,
    IReadOnlyCollection<string> OutcomeNames,
    IReadOnlyCollection<ActivityExecutionBookmarkSummaryView> Bookmarks,
    IReadOnlyCollection<ActivityExecutionIncidentSummaryView> Incidents,
    IReadOnlyCollection<ActivityExecutionInspectionValueSnapshotView> ValueSnapshots,
    ActivityExecutionAttemptView? Attempt,
    ActivityExecutionBoundaryView? Boundary,
    IReadOnlyDictionary<string, string> Metadata)
{
    public static ActivityExecutionInspectionView From(
        ActivityExecutionInspectionProjection projection,
        ActivityExecutionBoundary? boundary = null,
        bool canInspectSensitiveValues = false,
        ActivityExecutionAttemptNavigation? attemptNavigation = null,
        bool canResolveValuePayloads = false) =>
        new(
            projection.ActivityExecutionId,
            projection.WorkflowExecutionId,
            projection.ExecutableNodeId,
            projection.AuthoredActivityId,
            projection.ActivityType,
            projection.ActivityTypeVersion,
            projection.Status.ToString(),
            projection.SubStatus,
            projection.ExecutionSequence,
            projection.ScheduledAt,
            projection.StartedAt,
            projection.CompletedAt,
            projection.FirstCheckpointId,
            projection.LastCheckpointId,
            projection.LastCommittedAt,
            ActivitySchedulingProvenanceView.From(projection.Provenance, canInspectSensitiveValues),
            projection.OutcomeNames,
            projection.Bookmarks.Select(ActivityExecutionBookmarkSummaryView.From).ToArray(),
            projection.Incidents.Select(x => ActivityExecutionIncidentSummaryView.From(x, canInspectSensitiveValues)).ToArray(),
            projection.ValueSnapshots.Select((x, index) => ActivityExecutionInspectionValueSnapshotView.From(
                x,
                projection.ActivityExecutionId,
                index,
                canInspectSensitiveValues,
                canResolveValuePayloads)).ToArray(),
            ActivityExecutionAttemptView.From(attemptNavigation, projection.Attempt ?? projection.Provenance.Attempt),
            ActivityExecutionBoundaryView.From(boundary),
            ActivityExecutionInspectionDisclosure.Metadata(projection.Metadata, canInspectSensitiveValues))
        {
            WorkflowStateEffects = StepWorkflowStateEffects.Read(projection.Metadata), WorkflowStateEffectReceipts = StepWorkflowStateEffects.ReadReceipts(projection.Metadata),
            Warnings = ExecutionWarningView.From(projection)
        };

    /// <summary>
    /// The write-history records of this execution (spec 1221 FR-024): applied writes, lost-update warnings and
    /// <c>Fault</c> refusals, each value as a state only. Absent when the execution wrote no variable.
    /// </summary>
    public IReadOnlyCollection<VariableWriteRecordView>? VariableWrites { get; init; }

    /// <summary>The completion a <c>Fault</c> lost update refused, which <c>AcceptRecordedCompletion/1</c> applies (spec 1221 FR-017).</summary>
    public RecordedCompletionView? RecordedCompletion { get; init; }

    /// <summary>The input evaluations a background admission refresh superseded (spec 1221 FR-018, FR-020).</summary>
    public IReadOnlyCollection<ActivityInputRefreshView>? InputRefreshes { get; init; }

    /// <summary>
    /// The warnings this execution raised (spec 1228, the shared run-time warning channel): first those of its input
    /// expressions, then those of its steps. None carries a value (spec 1229 FR-006). Absent when there were none.
    /// </summary>
    public IReadOnlyCollection<ExecutionWarningView>? Warnings { get; init; }

    /// <summary>Accepted workflow-state effects, with no attempted values or output names.</summary>
    public IReadOnlyCollection<string> WorkflowStateEffects { get; init; } = [];

    /// <summary>Value-free accepted evaluation attribution, preserved across later failures.</summary>
    public IReadOnlyCollection<StepWorkflowStateEffectReceipt> WorkflowStateEffectReceipts { get; init; } = [];


    /// <summary>
    /// Adds the variable-lifecycle records the execution's durable state keeps (spec 1221) to this view. Record i is
    /// the state's <c>VariableWrites[i]</c>, so a later per-entry read (spec 1229) can address it by that index.
    /// </summary>
    /// <param name="canDiscloseDigest">Whether the caller may see value digests: only one who may both inspect sensitive values and resolve their payloads.</param>
    public ActivityExecutionInspectionView WithVariableLifecycle(ActivityExecutionState? state, bool canDiscloseDigest) =>
        state is null
            ? this
            : this with
            {
                VariableWrites = state.VariableWrites is { Count: > 0 } writes
                    ? writes.Select(record => VariableWriteRecordView.From(record, ValueSnapshots, canDiscloseDigest)).ToArray()
                    : null,
                RecordedCompletion = RecordedCompletionView.From(state.RecordedCompletion),
                InputRefreshes = state.InputRefreshes is { Count: > 0 } refreshes
                    ? refreshes.Select(ActivityInputRefreshView.From).ToArray()
                    : null,
                Warnings = ExecutionWarningView.From(state),
                WorkflowStateEffects = StepWorkflowStateEffects.Read(state.Metadata),
                WorkflowStateEffectReceipts = StepWorkflowStateEffects.ReadReceipts(state.Metadata)
            };
}

public sealed record ActivityExecutionAttemptView(
    int AttemptNumber,
    string FirstAttemptActivityExecutionId,
    string? PreviousAttemptActivityExecutionId,
    string? NextAttemptActivityExecutionId,
    int? TotalAttempts)
{
    public static ActivityExecutionAttemptView? From(ActivityExecutionAttemptLineage? attempt) =>
        attempt is null ? null : new(
            attempt.AttemptNumber,
            attempt.FirstAttemptActivityExecutionId,
            attempt.PreviousAttemptActivityExecutionId,
            null,
            null);

    public static ActivityExecutionAttemptView? From(
        ActivityExecutionAttemptNavigation? navigation,
        ActivityExecutionAttemptLineage? fallback) =>
        navigation is null
            ? From(fallback)
            : new(
                navigation.Lineage.AttemptNumber,
                navigation.Lineage.FirstAttemptActivityExecutionId,
                navigation.Lineage.PreviousAttemptActivityExecutionId,
                navigation.NextAttemptActivityExecutionId,
                navigation.TotalAttempts);
}

public sealed record ActivityExecutionBoundaryView(
    string Kind,
    string DefinitionId,
    string DefinitionVersionId,
    string Version,
    string TemplateHash,
    IReadOnlyList<ActivityInvocationOriginSegmentView> InvocationOrigin,
    string ExecutionScopeId,
    bool HasChildren,
    int DirectChildCount,
    long CommittedDescendantCount,
    ActivityExecutionHierarchyAggregateView Aggregate,
    bool LayoutAvailable)
{
    public static ActivityExecutionBoundaryView? From(ActivityExecutionBoundary? boundary) => boundary is null ? null : new(
        boundary.Kind,
        boundary.DefinitionId,
        boundary.DefinitionVersionId,
        boundary.Version,
        boundary.TemplateHash,
        boundary.InvocationOrigin.Segments.Select(ActivityInvocationOriginSegmentView.From).ToArray(),
        boundary.ExecutionScopeId,
        boundary.HasChildren,
        boundary.DirectChildCount,
        boundary.CommittedDescendantCount,
        ActivityExecutionHierarchyAggregateView.From(boundary.Aggregate),
        boundary.LayoutAvailable);
}

public sealed record ActivityInvocationOriginSegmentView(string Kind, string Id)
{
    public static ActivityInvocationOriginSegmentView From(ActivityInvocationOriginSegment segment) =>
        new(segment.Kind.ToString(), segment.Id);
}

public sealed record ActivityExecutionHierarchyAggregateView(
    string Status,
    long Total,
    long Scheduled,
    long Running,
    long Suspended,
    long Completed,
    long Faulted,
    long Cancelled,
    long BlockingIncidentCount,
    long RetryCount,
    long LastExecutionSequence)
{
    public static ActivityExecutionHierarchyAggregateView From(ActivityExecutionHierarchyAggregate value) => new(
        value.Status.ToString(), value.Total, value.Scheduled, value.Running, value.Suspended, value.Completed,
        value.Faulted, value.Cancelled, value.BlockingIncidentCount, value.RetryCount, value.LastExecutionSequence);
}

public sealed record ActivitySchedulingProvenanceView(
    string? ParentActivityExecutionId,
    string? SchedulingActivityExecutionId,
    string? SchedulingWorkflowExecutionId,
    string? BranchId,
    string? IterationId,
    string? ExecutionPathId,
    string? ExecutionScopeId,
    string? SchedulingCause,
    IReadOnlyDictionary<string, string> Metadata)
{
    public static ActivitySchedulingProvenanceView From(
        ActivitySchedulingProvenance provenance,
        bool canInspectSensitiveValues = false) =>
        new(
            provenance.ParentActivityExecutionId,
            provenance.SchedulingActivityExecutionId,
            provenance.SchedulingWorkflowExecutionId,
            provenance.BranchId,
            provenance.IterationId,
            provenance.ExecutionPathId,
            provenance.ExecutionScopeId,
            provenance.SchedulingCause,
            ActivityExecutionInspectionDisclosure.Metadata(provenance.Metadata, canInspectSensitiveValues));
}

public sealed record ActivityExecutionBookmarkSummaryView(
    ActivityExecutionBookmarkIdentityView Identity,
    string StimulusType,
    string StimulusHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt)
{
    public static ActivityExecutionBookmarkSummaryView From(ActivityExecutionBookmarkSummary summary) =>
        new(
            new(
                summary.Identity.BookmarkId,
                summary.Identity.WorkflowExecutionId,
                summary.Identity.ActivityExecutionId,
                summary.Identity.ResumeTargetId),
            summary.StimulusType,
            summary.StimulusHash,
            summary.CreatedAt,
            summary.ExpiresAt);
}

public sealed record ActivityExecutionBookmarkIdentityView(
    string BookmarkId,
    string WorkflowExecutionId,
    string ActivityExecutionId,
    string ResumeTargetId);

public sealed record ActivityExecutionIncidentSummaryView(
    string IncidentId,
    string Severity,
    string Status,
    IncidentResolutionOutcomeView? ResolutionOutcome,
    string FailureType,
    string Message,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    bool IsBlocking,
    ActivityExecutionIncidentCausationView? Causation,
    IReadOnlyDictionary<string, string> Metadata)
{
    public static ActivityExecutionIncidentSummaryView From(
        ActivityExecutionIncidentSummary summary,
        bool canInspectSensitiveValues = false) =>
        new(
            summary.IncidentId,
            summary.Severity.ToString(),
            summary.Status.ToString(),
            IncidentResolutionOutcomeView.From(summary.ResolutionOutcome),
            summary.FailureType,
            canInspectSensitiveValues ? summary.Message : "Incident details are redacted.",
            summary.CreatedAt,
            summary.ResolvedAt,
            summary.IsBlocking,
            ActivityExecutionIncidentCausationView.From(summary.Causation),
            ActivityExecutionInspectionDisclosure.Metadata(summary.Metadata, canInspectSensitiveValues));
}

public sealed record ActivityExecutionIncidentCausationView(
    string IncidentId,
    string ActivityExecutionId,
    string? ExecutableNodeId,
    string Kind)
{
    public static ActivityExecutionIncidentCausationView? From(ActivityExecutionIncidentCausation? causation) =>
        causation is null
            ? null
            : new(causation.IncidentId, causation.ActivityExecutionId, causation.ExecutableNodeId, causation.Kind);
}

/// <summary>
/// One value evidence record of an activity execution. Its factories leave <see cref="Payload"/> and
/// <see cref="Snapshot"/> null, so a captured value reaches a client only through the separately authorized
/// value-payload read.
/// </summary>
/// <remarks>
/// A withheld value is rendered by its marker: <see cref="WithheldKind"/> names the
/// <c>WithheldValueKind</c> and <see cref="SecretReferenceName"/> the secret reference behind a secret-bound input. Both
/// are shown to every caller that may inspect the execution, because neither is a value. A withheld record is always
/// reported as sensitive, and its capture state and access state are always <c>unavailable</c>, whatever payload it
/// carries beside its marker: there is no value to show or resolve.
/// </remarks>
public sealed record ActivityExecutionInspectionValueSnapshotView(
    string EvidenceId,
    string Name,
    string Subject,
    string CaptureMode,
    string CaptureState,
    RuntimeValueTypeDescriptor? Type,
    DateTimeOffset CapturedAt,
    JsonElement? Payload,
    JsonElement? Snapshot,
    string CaptureReason,
    bool IsSensitive,
    IReadOnlyDictionary<string, string> Metadata,
    string? InputKey = null,
    string? EvaluationId = null,
    string? EvaluationPhase = null,
    long? EvaluationSequence = null,
    string? AccessState = null,
    RuntimeInputEvaluationFailure? Failure = null,
    string? WithheldKind = null,
    string? SecretReferenceName = null)
{
    public static ActivityExecutionInspectionValueSnapshotView From(ActivityExecutionInspectionValueSnapshot snapshot, bool canInspectSensitiveValues = false) =>
        From(snapshot, "unknown", 0, canInspectSensitiveValues, false);

    public static ActivityExecutionInspectionValueSnapshotView From(
        ActivityExecutionInspectionValueSnapshot snapshot,
        string activityExecutionId,
        int ordinal,
        bool canInspectSensitiveValues,
        bool canResolveValuePayloads)
    {
        var withheldKind = ActivityExecutionInspectionDisclosure.WithheldKind(snapshot);
        return new(
            snapshot.EvidenceId ?? ActivityExecutionValueEvidenceIdentity.Create(activityExecutionId, snapshot, ordinal),
            snapshot.Name,
            snapshot.Subject.ToString(),
            snapshot.CaptureMode.ToString(),
            withheldKind is null ? DetermineCaptureState(snapshot) : "unavailable",
            snapshot.Type,
            snapshot.CapturedAt,
            null,
            null,
            snapshot.CaptureReason,
            snapshot.IsSensitive || withheldKind is not null,
            ActivityExecutionInspectionDisclosure.Metadata(snapshot.Metadata, canInspectSensitiveValues),
            snapshot.InputKey,
            snapshot.EvaluationId,
            snapshot.Phase,
            snapshot.Sequence,
            withheldKind is null ? DetermineAccessState(snapshot, canInspectSensitiveValues, canResolveValuePayloads) : "unavailable",
            canInspectSensitiveValues ? snapshot.Failure : null,
            withheldKind,
            withheldKind is null ? null : snapshot.Metadata.GetValueOrDefault(RuntimeMetadataKeys.SecretReferenceName));
    }

    private static string DetermineCaptureState(ActivityExecutionInspectionValueSnapshot snapshot) =>
        snapshot.Failure is not null
            ? "captureFailed"
            : snapshot.CaptureMode switch
        {
            RuntimePayloadCaptureMode.None => "notCaptured",
            RuntimePayloadCaptureMode.MetadataOnly => "metadataOnly",
            RuntimePayloadCaptureMode.DiagnosticSnapshot when snapshot.Payload is not null => "diagnosticSnapshotCaptured",
            RuntimePayloadCaptureMode.Payload when snapshot.Payload is not null => "payloadCaptured",
            _ => "unavailable"
        };

    private static string DetermineAccessState(
        ActivityExecutionInspectionValueSnapshot snapshot,
        bool canInspectSensitiveValues,
        bool canResolveValuePayloads)
    {
        if (snapshot.Payload is null ||
            snapshot.CaptureMode is not (RuntimePayloadCaptureMode.DiagnosticSnapshot or RuntimePayloadCaptureMode.Payload))
            return "unavailable";
        if (!canInspectSensitiveValues)
            return "redacted";
        return canResolveValuePayloads ? "resolutionAvailable" : "resolutionPermissionRequired";
    }
}

public sealed record ActivityExecutionInspectionSummaryView(
    string ActivityExecutionId,
    string WorkflowExecutionId,
    string ExecutableNodeId,
    string AuthoredActivityId,
    string ActivityType,
    string ActivityTypeVersion,
    string Status,
    string? SubStatus,
    long ExecutionSequence,
    DateTimeOffset ScheduledAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? FirstCheckpointId,
    string? LastCheckpointId,
    DateTimeOffset? LastCommittedAt,
    ActivitySchedulingProvenanceView Provenance,
    IReadOnlyCollection<string> OutcomeNames,
    int BookmarkCount,
    int IncidentCount,
    int ValueSnapshotCount,
    IReadOnlyDictionary<string, string> Metadata)
{
    /// <summary>Accepted workflow-state kinds available without payload access.</summary>
    public IReadOnlyCollection<string> WorkflowStateEffects { get; init; } = [];

    /// <summary>Value-free accepted evaluation attribution, preserved across later failures.</summary>
    public IReadOnlyCollection<StepWorkflowStateEffectReceipt> WorkflowStateEffectReceipts { get; init; } = [];

    public static ActivityExecutionInspectionSummaryView From(ActivityExecutionInspectionSummaryProjection projection) =>
        new(
            projection.ActivityExecutionId,
            projection.WorkflowExecutionId,
            projection.ExecutableNodeId,
            projection.AuthoredActivityId,
            projection.ActivityType,
            projection.ActivityTypeVersion,
            projection.Status.ToString(),
            projection.SubStatus,
            projection.ExecutionSequence,
            projection.ScheduledAt,
            projection.StartedAt,
            projection.CompletedAt,
            projection.FirstCheckpointId,
            projection.LastCheckpointId,
            projection.LastCommittedAt,
            ActivitySchedulingProvenanceView.From(projection.Provenance, canInspectSensitiveValues: false),
            projection.OutcomeNames,
            projection.BookmarkCount,
            projection.IncidentCount,
            projection.ValueSnapshotCount,
            ActivityExecutionInspectionDisclosure.EmptyMetadata)
        { WorkflowStateEffects = StepWorkflowStateEffects.Read(projection.Metadata), WorkflowStateEffectReceipts = StepWorkflowStateEffects.ReadReceipts(projection.Metadata) };
}

public sealed record ActivityExecutionStateView(
    string ActivityExecutionId,
    string WorkflowExecutionId,
    string ExecutableNodeId,
    string AuthoredActivityId,
    string ActivityType,
    string ActivityTypeVersion,
    string Status,
    string? SubStatus,
    DateTimeOffset ScheduledAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? SchedulingActivityExecutionId,
    string? ParentActivityExecutionId,
    string? BranchId,
    string? IterationId,
    int? CallStackDepth,
    IReadOnlyCollection<string> BookmarkIds,
    IReadOnlyCollection<string> IncidentIds,
    int FaultCount,
    int AggregateFaultCount,
    IReadOnlyDictionary<string, string> Metadata)
{
    public static ActivityExecutionStateView From(ActivityExecutionState state) =>
        new(
            state.Execution.ActivityExecutionId,
            state.Execution.WorkflowExecutionId,
            state.Execution.ExecutableNodeId,
            state.Execution.AuthoredActivityId,
            state.Execution.ActivityType,
            state.Execution.ActivityTypeVersion,
            state.Status.ToString(),
            state.SubStatus,
            state.ScheduledAt,
            state.StartedAt,
            state.CompletedAt,
            state.SchedulingActivityExecutionId,
            state.ParentActivityExecutionId,
            state.BranchId,
            state.IterationId,
            state.CallStackDepth,
            state.BookmarkIds,
            state.IncidentIds,
            state.FaultCount,
            state.AggregateFaultCount,
            ActivityExecutionInspectionDisclosure.EmptyMetadata);
}

public sealed record IncidentStateView(
    string IncidentId,
    string WorkflowExecutionId,
    string? ActivityExecutionId,
    string? ExecutableNodeId,
    string Severity,
    string Status,
    IncidentResolutionOutcomeView? ResolutionOutcome,
    string FailureType,
    string Message,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    bool IsBlocking,
    IReadOnlyDictionary<string, string> Metadata)
{
    public static IncidentStateView From(IncidentState state, bool canInspectSensitiveValues = false) =>
        new(
            state.IncidentId,
            state.WorkflowExecutionId,
            state.ActivityExecutionId,
            state.ExecutableNodeId,
            state.Severity.ToString(),
            state.Status.ToString(),
            IncidentResolutionOutcomeView.From(state.ResolutionOutcome),
            state.FailureType,
            canInspectSensitiveValues ? state.Message : "Incident details are redacted.",
            state.CreatedAt,
            state.ResolvedAt,
            state.IsBlocking,
            ActivityExecutionInspectionDisclosure.Metadata(state.Metadata, canInspectSensitiveValues));
}

public sealed record IncidentStrategyReferenceView(string Alias, string Version);

public sealed record IncidentResolutionOutcomeView(
    string ActionKind,
    DateTimeOffset AppliedAt,
    IncidentStrategyReferenceView? Strategy,
    string? SystemSource,
    IReadOnlyDictionary<string, string> Metadata)
{
    public static IncidentResolutionOutcomeView? From(IncidentResolutionOutcome? outcome) =>
        outcome is null
            ? null
            : new(
                outcome.ActionKind,
                outcome.AppliedAt,
                outcome.Strategy is null
                    ? null
                    : new IncidentStrategyReferenceView(outcome.Strategy.Alias, outcome.Strategy.Version),
                outcome.SystemSource,
                outcome.Metadata);
}

internal static class ActivityExecutionInspectionDisclosure
{
    public static IReadOnlyDictionary<string, string> EmptyMetadata { get; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal));

    public static IReadOnlyDictionary<string, string> Metadata(
        IReadOnlyDictionary<string, string> metadata,
        bool canInspectSensitiveValues) =>
        canInspectSensitiveValues ? metadata : EmptyMetadata;

    /// <summary>
    /// The <c>WithheldValueKind</c> of a value evidence record whose envelope was withheld, or null. The
    /// marker is the inspection metadata the runtime records for it; a withheld record has no value to show or resolve.
    /// </summary>
    public static string? WithheldKind(ActivityExecutionInspectionValueSnapshot snapshot) =>
        snapshot.Metadata.TryGetValue(RuntimeMetadataKeys.WithheldKind, out var kind) && !string.IsNullOrWhiteSpace(kind)
            ? kind
            : null;
}

public sealed record WorkflowExecutionStartDispatchView(
    string? WorkflowExecutionId,
    string ArtifactId,
    string ArtifactVersion,
    string ArtifactHash,
    string CommandDispatchStatus,
    string EnvelopeId,
    string? AgentId,
    string AgentProviderName,
    string? Reason,
    string? SourceReferenceId = null,
    string? PublicationId = null,
    string? SlotId = null,
    bool Shed = false,
    int? RetryAfterSeconds = null)
{
    internal const string PersistenceOutcomeUnknown = "Unknown";

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PersistenceOutcome { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ActorStatus { get; init; }

    public static WorkflowExecutionStartDispatchView From(WorkflowExecutionStartDispatchResult result)
    {
        var metadata = result.CommandDispatch.Metadata;
        var outcome = metadata.GetValueOrDefault(RuntimeMetadataKeys.KernelPersistenceOutcome);
        var hasAddress = outcome is null or "Committed";
        return new(
            hasAddress ? result.WorkflowExecutionId : null,
            result.PinnedExecutable.ArtifactId,
            result.PinnedSource?.ArtifactVersion ?? result.PinnedExecutable.ArtifactVersion,
            result.PinnedExecutable.ArtifactHash,
            result.CommandDispatch.Status.ToString(),
            result.CommandDispatch.EnvelopeId,
            hasAddress ? result.Agent.AgentId : null,
            result.Agent.ProviderName,
            result.CommandDispatch.Reason,
            result.PinnedSource?.SourceReferenceId,
            result.PinnedSource?.PublicationId,
            result.PinnedSource?.SlotId,
            // Deferred alone does not identify backpressure — the distributed leaf returns it for "forwarded to the
            // owning node" — so the shed marker is lifted out of the dispatch metadata rather than inferred from the
            // status. The endpoint needs it to choose 429 over 200 (RB1, #1235).
            IsShed(metadata), ReadRetryAfterSeconds(metadata))
        {
            PersistenceOutcome = outcome,
            ActorStatus = metadata.GetValueOrDefault(RuntimeMetadataKeys.KernelStartActorStatus)
        };
    }

    private static bool IsShed(IReadOnlyDictionary<string, string> metadata) =>
        metadata.TryGetValue(RuntimeMetadataKeys.DispatchShed, out var shed) &&
        string.Equals(shed, "true", StringComparison.Ordinal);

    private static int? ReadRetryAfterSeconds(IReadOnlyDictionary<string, string> metadata) =>
        metadata.TryGetValue(RuntimeMetadataKeys.DispatchRetryAfterSeconds, out var seconds) &&
        int.TryParse(seconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
}

/// <summary>
/// One warning an execution raised (spec 1228): its stable code, severity and message, where it came from (an input
/// expression or the step), and structured details such as the paths it names. It never carries a value.
/// </summary>
public sealed record ExecutionWarningView(
    string Code,
    string Severity,
    string Message,
    string Source,
    string? InputKey,
    string ExecutableNodeId,
    string ActivityExecutionId,
    IReadOnlyDictionary<string, string> Details)
{
    public const string InputSource = "input";
    public const string StepSource = "step";

    public static IReadOnlyCollection<ExecutionWarningView>? From(ActivityExecutionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var views = (state.InputSnapshot?.Warnings ?? []).Select(warning => From(warning, InputSource, state))
            .Concat((state.Warnings ?? []).Select(warning => From(warning, StepSource, state)))
            .ToArray();
        return views.Length == 0 ? null : views;
    }

    /// <summary>The warnings a projection carries (#6795): a warning that names an input came from it, any other from the step.</summary>
    public static IReadOnlyCollection<ExecutionWarningView>? From(ActivityExecutionInspectionProjection projection)
    {
        ArgumentNullException.ThrowIfNull(projection);
        if (projection.Warnings is not { Count: > 0 } warnings) return null;
        return warnings.Select(warning => From(warning, warning.Details?.ContainsKey("input") == true ? InputSource : StepSource,
            projection.ExecutableNodeId, projection.ActivityExecutionId)).ToArray();
    }

    private static ExecutionWarningView From(Elsa.Expressions.Core.Models.ExecutionWarning warning, string source, ActivityExecutionState state) =>
        From(warning, source, state.Execution.ExecutableNodeId, state.InvocationId);

    private static ExecutionWarningView From(Elsa.Expressions.Core.Models.ExecutionWarning warning, string source, string executableNodeId, string activityExecutionId)
    {
        var details = warning.Details ?? new Dictionary<string, string>();
        return new(
            warning.Code,
            warning.Severity.ToString(),
            warning.Message,
            source,
            source == InputSource ? details.GetValueOrDefault("input") : null,
            executableNodeId,
            activityExecutionId,
            details.Where(item => !(source == InputSource && item.Key == "input"))
                .OrderBy(item => item.Key, StringComparer.Ordinal)
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal));
    }
}
