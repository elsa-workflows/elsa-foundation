using System.Diagnostics;
using System.Globalization;
using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Immutable provider-neutral partition identity transported with an execution command.</summary>
public sealed record WorkflowExecutionPartition
{
    public const string DefaultValue = "default";

    public WorkflowExecutionPartition(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
            throw new ArgumentException("Workflow execution partition values cannot have leading or trailing whitespace.", nameof(value));

        Value = value;
    }

    public string Value { get; }
}

public sealed class WorkflowExecutionCommandEnvelope
{
    public WorkflowExecutionCommandEnvelope(
        string envelopeId,
        string workflowExecutionId,
        WorkflowExecutionCommand command,
        string idempotencyKey,
        WorkflowExecutionCommandDeliveryMode deliveryMode,
        DateTimeOffset enqueuedAt,
        long? sequence = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        WorkflowExecutionPartition? partition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(envelopeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);

        if (sequence < 0)
            throw new ArgumentOutOfRangeException(nameof(sequence), "Command delivery sequence cannot be negative.");

        if (!string.Equals(workflowExecutionId, command.WorkflowExecutionId, StringComparison.Ordinal))
            throw new ArgumentException("Envelope workflow execution ID must match the command workflow execution ID.", nameof(workflowExecutionId));

        EnvelopeId = envelopeId;
        Command = command;
        WorkflowExecutionId = workflowExecutionId;
        IdempotencyKey = idempotencyKey;
        DeliveryMode = deliveryMode;
        Sequence = sequence;
        EnqueuedAt = enqueuedAt;
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
        Partition = partition ?? new WorkflowExecutionPartition(WorkflowExecutionPartition.DefaultValue);
    }

    public string EnvelopeId { get; }
    public WorkflowExecutionCommand Command { get; }
    public string WorkflowExecutionId { get; }
    public string IdempotencyKey { get; }
    public WorkflowExecutionCommandDeliveryMode DeliveryMode { get; }
    public long? Sequence { get; }
    public DateTimeOffset EnqueuedAt { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
    public WorkflowExecutionPartition Partition { get; }
}

public sealed class WorkflowExecutionCommandDispatchResult
{
    public WorkflowExecutionCommandDispatchResult(
        string envelopeId,
        string workflowExecutionId,
        WorkflowExecutionCommandDispatchStatus status,
        DateTimeOffset recordedAt,
        string? reason = null,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(envelopeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);

        if (reason is not null && string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Command dispatch reason cannot be blank when provided.", nameof(reason));

        if (status is WorkflowExecutionCommandDispatchStatus.Rejected or WorkflowExecutionCommandDispatchStatus.Deferred or WorkflowExecutionCommandDispatchStatus.AcceptedButFaulted)
            ArgumentNullException.ThrowIfNull(reason);

        if (status == WorkflowExecutionCommandDispatchStatus.Accepted && reason is not null)
            throw new ArgumentException("Accepted command dispatch results cannot carry a reason.", nameof(reason));

        EnvelopeId = envelopeId;
        WorkflowExecutionId = workflowExecutionId;
        Status = status;
        RecordedAt = recordedAt;
        Reason = reason;
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
    }

    public string EnvelopeId { get; }
    public string WorkflowExecutionId { get; }
    public WorkflowExecutionCommandDispatchStatus Status { get; }
    public DateTimeOffset RecordedAt { get; }
    public string? Reason { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }

    /// <summary>
    /// Whether runtime admission refused the command at capacity (RB1, #1235). A shed start wrote nothing and left its
    /// idempotency key unconsumed, so the caller must retry it rather than treat it as started (#2548). <c>Deferred</c>
    /// alone does not identify a shed: the distributed leaf also returns it for "forwarded to the owning node".
    /// </summary>
    public bool IsShed =>
        Metadata.TryGetValue(RuntimeMetadataKeys.DispatchShed, out var shed) &&
        string.Equals(shed, "true", StringComparison.Ordinal);

    /// <summary>The Retry-After hint accompanying a shed result, or <c>null</c> when none was given.</summary>
    public TimeSpan? ShedRetryAfter =>
        IsShed &&
        Metadata.TryGetValue(RuntimeMetadataKeys.DispatchRetryAfterSeconds, out var seconds) &&
        int.TryParse(seconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
        parsed > 0
            ? TimeSpan.FromSeconds(parsed)
            : null;
}

public sealed class WorkflowExecutionCommandDispatchOptions
{
    public static readonly WorkflowExecutionCommandDispatchOptions Default = new();

    public WorkflowExecutionCommandDispatchOptions(
        IServiceProvider? ambientServices = null,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        AmbientServices = ambientServices;
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
    }

    public IServiceProvider? AmbientServices { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
    public WorkflowTestRunReplyBudget? TestRunReplyBudget { get; init; }

    public WorkflowTestRunHttpBudget? TestRunHttpBudget
    {
        get => TestRunReplyBudget is { } budget ? new(budget.StartedAtTimestamp, budget.Timeout) : null;
        init => TestRunReplyBudget = value is null ? null : new(value.StartedAtTimestamp, value.Timeout);
    }
}

/// <summary>Elapsed-time budget for the selected test request, including preparation and reply delivery.</summary>
public sealed class WorkflowTestRunReplyBudget(long startedAtTimestamp, TimeSpan timeout)
{
    public long StartedAtTimestamp { get; } = startedAtTimestamp;
    public TimeSpan Timeout { get; } = timeout;
    public TimeSpan Remaining => Timeout - Stopwatch.GetElapsedTime(StartedAtTimestamp);
}

/// <summary>The selected scoped HTTP target's elapsed-time budget, including request preparation and response delivery.</summary>
public sealed record WorkflowTestRunHttpBudget(long StartedAtTimestamp, TimeSpan Timeout)
{
    public TimeSpan Remaining => Timeout - Stopwatch.GetElapsedTime(StartedAtTimestamp);
}

public sealed class WorkflowExecutionActorActivationRequest
{
    public WorkflowExecutionActorActivationRequest(
        string workflowExecutionId,
        WorkflowExecutionActorActivationReason reason,
        DateTimeOffset requestedAt,
        string requestedBy,
        WorkflowExecutionActorCapabilities requiredCapabilities,
        IReadOnlyDictionary<string, string>? metadata = null,
        WorkflowExecutionPartition? partition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedBy);

        WorkflowExecutionId = workflowExecutionId;
        Reason = reason;
        RequestedAt = requestedAt;
        RequestedBy = requestedBy;
        RequiredCapabilities = requiredCapabilities;
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
        Partition = partition ?? new WorkflowExecutionPartition(WorkflowExecutionPartition.DefaultValue);
    }

    public string WorkflowExecutionId { get; }
    public WorkflowExecutionActorActivationReason Reason { get; }
    public DateTimeOffset RequestedAt { get; }
    public string RequestedBy { get; }
    public WorkflowExecutionActorCapabilities RequiredCapabilities { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
    public WorkflowExecutionPartition Partition { get; }
}

public sealed class WorkflowExecutionActorDescriptor
{
    public WorkflowExecutionActorDescriptor(
        string workflowExecutionId,
        string agentId,
        string providerName,
        WorkflowExecutionActorStatus status,
        WorkflowExecutionActorCapabilities capabilities,
        DateTimeOffset activatedAt,
        string? lastCheckpointId = null,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);

        if (lastCheckpointId is not null && string.IsNullOrWhiteSpace(lastCheckpointId))
            throw new ArgumentException("Last checkpoint ID cannot be blank when provided.", nameof(lastCheckpointId));

        WorkflowExecutionId = workflowExecutionId;
        AgentId = agentId;
        ProviderName = providerName;
        Status = status;
        Capabilities = capabilities;
        ActivatedAt = activatedAt;
        LastCheckpointId = lastCheckpointId;
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
    }

    public string WorkflowExecutionId { get; }
    public string AgentId { get; }
    public string ProviderName { get; }
    public WorkflowExecutionActorStatus Status { get; }
    public WorkflowExecutionActorCapabilities Capabilities { get; }
    public DateTimeOffset ActivatedAt { get; }
    public string? LastCheckpointId { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
}

public sealed class WorkflowExecutionActorPassivationRequest
{
    public WorkflowExecutionActorPassivationRequest(
        string workflowExecutionId,
        WorkflowExecutionActorPassivationBoundary boundary,
        DateTimeOffset requestedAt,
        string reason,
        IReadOnlyDictionary<string, string>? metadata = null,
        WorkflowExecutionPartition? partition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        WorkflowExecutionId = workflowExecutionId;
        Boundary = boundary;
        RequestedAt = requestedAt;
        Reason = reason;
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
        Partition = partition ?? new WorkflowExecutionPartition(WorkflowExecutionPartition.DefaultValue);
    }

    public string WorkflowExecutionId { get; }
    public WorkflowExecutionActorPassivationBoundary Boundary { get; }
    public DateTimeOffset RequestedAt { get; }
    public string Reason { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
    public WorkflowExecutionPartition Partition { get; }
}

[Flags]
public enum WorkflowExecutionActorCapabilities
{
    None = 0,
    InProcessMailbox = 1 << 0,
    DistributedPlacement = 1 << 1,
    LeaseFencing = 1 << 2,
    DurableTimers = 1 << 3,
    Passivation = 1 << 4
}

public enum WorkflowExecutionCommandDeliveryMode
{
    AtMostOnce,
    AtLeastOnce
}

public enum WorkflowExecutionCommandDispatchStatus
{
    Accepted,

    /// <summary>
    /// The command was accepted and its drain ran, but the workflow ended the turn faulted — a handler faulted or the
    /// post-commit outbox failed to deliver. Dispatch + drain succeeded mechanically; the workflow did not. This is a
    /// deliberately non-success status so callers that pattern-match success do not silently treat a faulted turn as
    /// healthy. The accompanying <see cref="WorkflowExecutionCommandDispatchResult.Reason"/> describes the fault.
    /// </summary>
    AcceptedButFaulted,

    Duplicate,
    Rejected,
    Deferred
}

public enum WorkflowExecutionActorActivationReason
{
    Start,
    ResumeBookmark,
    ContinueVolatileWait,
    SchedulerWork,
    ControlPlaneCommand,
    Recovery,
    GeneratedEvent
}

public enum WorkflowExecutionActorStatus
{
    Active,
    Passivating,
    Passivated,
    Unavailable
}

public enum WorkflowExecutionActorPassivationBoundary
{
    AfterCheckpointCommit,
    EnteringDurableSuspension,
    RegisteringVolatileWait,
    HostDrain,
    ProviderSafeBoundary
}
