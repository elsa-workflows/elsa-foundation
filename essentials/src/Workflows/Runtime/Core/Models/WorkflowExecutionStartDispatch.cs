using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Core.Models;

public sealed class WorkflowExecutionStartDispatchRequest
{
    public WorkflowExecutionStartDispatchRequest(
        string artifactId,
        string requestedBy,
        string? workflowExecutionId = null,
        string? idempotencyKey = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        IReadOnlyDictionary<string, object?>? variables = null,
        IReadOnlyDictionary<string, object?>? inputs = null,
        JsonElement? stimulusInput = null,
        string? triggerNodeId = null,
        WorkflowRunKind runKind = WorkflowRunKind.Unknown,
        WorkflowExecutableSourceSelection? sourceSelection = null,
        WorkflowExecutableProvenanceRequirement provenanceRequirement = WorkflowExecutableProvenanceRequirement.AllowReferenceLessLegacy,
        string? parentWorkflowExecutionId = null,
        string? correlationId = null,
        string? tenantId = null,
        WorkflowExecutionPartition? partition = null,
        WorkflowExecutionAuthoritySnapshot? authority = null,
        int dispatchNestingDepth = 0,
        WorkflowTestScope? testScope = null,
        IReadOnlyDictionary<string, string>? triggerMetadata = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedBy);

        if (workflowExecutionId is not null && string.IsNullOrWhiteSpace(workflowExecutionId))
            throw new ArgumentException("Workflow execution ID cannot be blank when provided.", nameof(workflowExecutionId));

        if (idempotencyKey is not null && string.IsNullOrWhiteSpace(idempotencyKey))
            throw new ArgumentException("Idempotency key cannot be blank when provided.", nameof(idempotencyKey));

        if (triggerNodeId is not null && string.IsNullOrWhiteSpace(triggerNodeId))
            throw new ArgumentException("Trigger node ID cannot be blank when provided.", nameof(triggerNodeId));
        ValidateOptional(parentWorkflowExecutionId, nameof(parentWorkflowExecutionId));
        ValidateOptional(correlationId, nameof(correlationId));
        ValidateOptional(tenantId, nameof(tenantId));
        ValidateDispatchNestingDepth(dispatchNestingDepth);
        ValidateTestScope(runKind, parentWorkflowExecutionId, tenantId, partition, testScope);

        authority ??= WorkflowExecutionAuthoritySnapshot.CreateRoot(requestedBy);
        if (!StringComparer.Ordinal.Equals(requestedBy, authority.SystemIdentity))
            throw new ArgumentException("RequestedBy must match the execution authority system identity.", nameof(authority));

        ArtifactId = artifactId;
        WorkflowExecutionId = workflowExecutionId;
        IdempotencyKey = idempotencyKey;
        RequestedBy = requestedBy;
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
        Variables = SnapshotValues(variables);
        Inputs = SnapshotValues(inputs);
        StimulusInput = stimulusInput?.Clone();
        TriggerNodeId = triggerNodeId;
        TriggerMetadata = RuntimeModelMetadata.Snapshot(triggerMetadata);
        RunKind = runKind;
        SourceSelection = sourceSelection;
        ProvenanceRequirement = provenanceRequirement;
        ParentWorkflowExecutionId = parentWorkflowExecutionId;
        CorrelationId = correlationId;
        TenantId = tenantId;
        Partition = partition;
        Authority = authority;
        DispatchNestingDepth = dispatchNestingDepth;
        TestScope = testScope;
    }

    public string ArtifactId { get; }
    public string? WorkflowExecutionId { get; }
    public string? IdempotencyKey { get; }
    public string RequestedBy { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }

    /// <summary>
    /// Initial workflow variable values keyed by variable name, seeded as durable runtime state at start so
    /// later activities resolve <c>variables.*</c> input expressions. Empty when none are supplied.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Variables { get; }

    /// <summary>
    /// Workflow input values keyed by input name, seeded as durable runtime state at start so later activities
    /// resolve <c>input.*</c> input expressions. Empty when none are supplied.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Inputs { get; }

    /// <summary>
    /// The stimulus payload that triggered this start, seeded as durable runtime state on its own
    /// reserved channel — the start-side counterpart of the resume path's
    /// <c>BookmarkResumeDispatchRequest.Input</c>. Deliberately NOT part of <see cref="Inputs"/>: it never
    /// shares the workflow-input namespace, so it cannot collide with author-declared inputs and cannot be
    /// forged through caller-facing input bags. Null for non-stimulus starts.
    /// </summary>
    public JsonElement? StimulusInput { get; }

    /// <summary>
    /// The executable node id of the matched trigger binding that started this run, carried on its
    /// own reserved channel — the start-side counterpart of the resume path's node identity. Lets a mid-flow-capable
    /// activity (e.g. <c>HttpEndpoint</c>) tell whether it is the node that triggered this run. Deliberately NOT part
    /// of <see cref="Inputs"/>: it never shares the workflow-input namespace, so it cannot collide with author-declared
    /// inputs and cannot be forged through caller-facing input bags. Null for direct (non-trigger) starts.
    /// </summary>
    public string? TriggerNodeId { get; }

    /// <summary>
    /// The matched trigger binding's free-form metadata map, carried verbatim from
    /// <c>WorkflowTriggerBinding.Metadata</c> on its own reserved channel — never part of <see cref="Inputs"/>.
    /// Seeded durably at start so a structural trigger activity (e.g. <c>BpmnProcess</c>) can read per-descriptor
    /// routing facets (such as the BPMN start element id). Empty for direct starts and metadata-less bindings.
    /// </summary>
    public IReadOnlyDictionary<string, string> TriggerMetadata { get; }

    /// <summary>
    /// The explicit durable classification to pin to this execution. Background Weaver callers use
    /// <see cref="WorkflowRunKind.BackgroundWeaverRun"/> through this typed start-dispatch API.
    /// </summary>
    public WorkflowRunKind RunKind { get; }

    /// <summary>
    /// Server-validated selector for the authoritative live source reference. The selector only disambiguates
    /// references; none of its values are copied into execution provenance until the dispatcher has matched them
    /// against the requested artifact, required scope and current liveness.
    /// </summary>
    public WorkflowExecutableSourceSelection? SourceSelection { get; }

    /// <summary>
    /// Controls whether a stored artifact without any source-reference history may use the internal seeded/direct
    /// compatibility path. Public execution surfaces require authoritative live provenance; internal callers that
    /// seed content-addressed artifacts directly retain the legacy null-provenance behavior explicitly.
    /// </summary>
    public WorkflowExecutableProvenanceRequirement ProvenanceRequirement { get; }
    public string? ParentWorkflowExecutionId { get; }
    public string? CorrelationId { get; }
    public string? TenantId { get; }

    /// <summary>Explicit partition for deferred/global delivery; null retains ambient-root compatibility.</summary>
    public WorkflowExecutionPartition? Partition { get; }

    /// <summary>Typed runtime-owned authority and root-initiator attribution.</summary>
    public WorkflowExecutionAuthoritySnapshot Authority { get; }

    /// <summary>Cross-workflow dispatch depth. Root and legacy requests default to zero.</summary>
    public int DispatchNestingDepth { get; }

    /// <summary>Authoritative finite test-run scope. Null for non-test and legacy starts.</summary>
    public WorkflowTestScope? TestScope { get; }

    private static IReadOnlyDictionary<string, object?> SnapshotValues(IReadOnlyDictionary<string, object?>? values) =>
        (values ?? new Dictionary<string, object?>()).ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);

    private static void ValidateOptional(string? value, string parameterName)
    {
        if (value is not null && string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Optional workflow start context values cannot be blank.", parameterName);
    }

    private static void ValidateDispatchNestingDepth(int value)
    {
        if (value < 0)
            throw new ArgumentOutOfRangeException(nameof(value), value, "Dispatch nesting depth cannot be negative.");
    }

    private static void ValidateTestScope(
        WorkflowRunKind runKind,
        string? parentWorkflowExecutionId,
        string? tenantId,
        WorkflowExecutionPartition? partition,
        WorkflowTestScope? testScope)
    {
        if (testScope is null)
        {
            if (runKind == WorkflowRunKind.TestRun && parentWorkflowExecutionId is null)
                throw new ArgumentException("A new root TestRun start requires an authoritative workflow test scope.", nameof(testScope));
            return;
        }
        if (runKind != WorkflowRunKind.TestRun)
            throw new ArgumentException("A workflow test scope requires TestRun run kind.", nameof(testScope));
        if (!StringComparer.Ordinal.Equals(tenantId, testScope.TenantId))
            throw new ArgumentException("The workflow test scope tenant must match the start tenant.", nameof(testScope));
        if (partition is not null && !Equals(partition, testScope.Partition))
            throw new ArgumentException("The workflow test scope partition must match the start partition.", nameof(testScope));
    }
}

public enum WorkflowExecutableProvenanceRequirement
{
    AllowReferenceLessLegacy,
    RequireLiveReference
}

/// <summary>Identifies the authoritative route by which an executable may be selected for a new start.</summary>
public enum WorkflowExecutableStartAuthorityKind
{
    LiveReference,
    StandaloneTrigger
}

/// <summary>
/// Selects an authoritative source reference without allowing callers to assert definition or version facts.
/// Direct execution uses <see cref="SourceReferenceId"/>; stimulus routing uses the activation/slot identity
/// already stamped on the server-owned trigger binding.
/// </summary>
public sealed record WorkflowExecutableSourceSelection
{
    public WorkflowExecutableSourceSelection(
        string? sourceReferenceId = null,
        string? activationId = null,
        string? slotId = null)
    {
        if (sourceReferenceId is not null && string.IsNullOrWhiteSpace(sourceReferenceId))
            throw new ArgumentException("Source reference ID cannot be blank when provided.", nameof(sourceReferenceId));
        if (activationId is not null && string.IsNullOrWhiteSpace(activationId))
            throw new ArgumentException("Activation ID cannot be blank when provided.", nameof(activationId));
        if (slotId is not null && string.IsNullOrWhiteSpace(slotId))
            throw new ArgumentException("Slot ID cannot be blank when provided.", nameof(slotId));
        if (sourceReferenceId is null && activationId is null && slotId is null)
            throw new ArgumentException("A source reference, activation or slot ID is required.");
        if (sourceReferenceId is not null && (activationId is not null || slotId is not null))
            throw new ArgumentException("Select by source reference ID or activation identity, not both.");

        SourceReferenceId = sourceReferenceId;
        ActivationId = activationId;
        SlotId = slotId;
    }

    public string? SourceReferenceId { get; }
    public string? ActivationId { get; }
    public string? SlotId { get; }
}

public sealed class WorkflowExecutionStartDispatchResult
{
    public WorkflowExecutionStartDispatchResult(
        string workflowExecutionId,
        WorkflowExecutableIdentity pinnedExecutable,
        WorkflowExecutionCommandDispatchResult commandDispatch,
        WorkflowExecutionActorDescriptor agent,
        WorkflowExecutableSourceProvenance? pinnedSource = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        ArgumentNullException.ThrowIfNull(pinnedExecutable);
        ArgumentNullException.ThrowIfNull(commandDispatch);
        ArgumentNullException.ThrowIfNull(agent);

        if (!string.Equals(workflowExecutionId, commandDispatch.WorkflowExecutionId, StringComparison.Ordinal))
            throw new ArgumentException("Start dispatch result workflow execution ID must match command dispatch result.", nameof(commandDispatch));

        if (!string.Equals(workflowExecutionId, agent.WorkflowExecutionId, StringComparison.Ordinal))
            throw new ArgumentException("Start dispatch result workflow execution ID must match agent descriptor.", nameof(agent));

        WorkflowExecutionId = workflowExecutionId;
        PinnedExecutable = pinnedExecutable;
        CommandDispatch = commandDispatch;
        Agent = agent;
        PinnedSource = pinnedSource;
    }

    public string WorkflowExecutionId { get; }
    public WorkflowExecutableIdentity PinnedExecutable { get; }
    public WorkflowExecutionCommandDispatchResult CommandDispatch { get; }
    public WorkflowExecutionActorDescriptor Agent { get; }
    public WorkflowExecutableSourceProvenance? PinnedSource { get; }

    /// <summary>An in-process reply for the authenticated request that owns this Test Run.</summary>
    [JsonIgnore]
    public WorkflowTestRunHeldReply? TestRunHeldReply { get; init; }

    /// <summary>The scoped Test Run finished before a workflow execution record was created.</summary>
    [JsonIgnore]
    public bool TestRunCompletedWithoutRecord { get; init; }
}
