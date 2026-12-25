using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Workflows.Runtime.Core.Models;

public sealed class RuntimeResumeBookmarkCommandPayload : IActivityCommandPayload
{
    public const string StimulusMatchedReason = "BookmarkStimulusMatched";

    public RuntimeResumeBookmarkCommandPayload(
        WorkflowExecutableIdentity pinnedExecutable,
        string bookmarkId,
        string activityExecutionId,
        string executableNodeId,
        string resumeTargetId,
        string stimulusType,
        string stimulusHash,
        JsonElement? input,
        string reason,
        RuntimeTypedTriggerDeliveryMetadata? triggerDelivery = null)
        : this(pinnedExecutable, bookmarkId, activityExecutionId, executableNodeId, resumeTargetId, stimulusType,
            stimulusHash, input, reason, triggerDelivery, testRunDelivery: null)
    {
    }

    [JsonConstructor]
    public RuntimeResumeBookmarkCommandPayload(
        WorkflowExecutableIdentity pinnedExecutable,
        string bookmarkId,
        string activityExecutionId,
        string executableNodeId,
        string resumeTargetId,
        string stimulusType,
        string stimulusHash,
        JsonElement? input,
        string reason,
        RuntimeTypedTriggerDeliveryMetadata? triggerDelivery,
        TestRunDeliveryReceipt? testRunDelivery)
    {
        ArgumentNullException.ThrowIfNull(pinnedExecutable);
        ArgumentException.ThrowIfNullOrWhiteSpace(bookmarkId);
        ArgumentException.ThrowIfNullOrWhiteSpace(activityExecutionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(executableNodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resumeTargetId);
        ArgumentException.ThrowIfNullOrWhiteSpace(stimulusType);
        ArgumentException.ThrowIfNullOrWhiteSpace(stimulusHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        PinnedExecutable = pinnedExecutable;
        BookmarkId = bookmarkId;
        ActivityExecutionId = activityExecutionId;
        ExecutableNodeId = executableNodeId;
        ResumeTargetId = resumeTargetId;
        StimulusType = stimulusType;
        StimulusHash = stimulusHash;
        Input = input?.Clone();
        Reason = reason;
        TriggerDelivery = triggerDelivery;
        TestRunDelivery = testRunDelivery;
    }

    /// <summary>Optional captured physical wait condition; only initial trigger admission consumes it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StimulusResumeRecipient? ExpectedBookmarkResume { get; init; }

    /// <summary>Optional immutable accepted external source; it carries no expiring delivery claim.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuntimeIngressWaitOrigin? IngressWaitOrigin { get; init; }

/// <summary>Optional safe source-owned event/delivery causation, separate from trigger payload and admission authority.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuntimeHistoryCausation? HistoryCausation { get; init; }

    public WorkflowExecutableIdentity PinnedExecutable { get; }
    public string BookmarkId { get; }
    public string ActivityExecutionId { get; }
    public string ExecutableNodeId { get; }
    public string ResumeTargetId { get; }
    public string StimulusType { get; }
    public string StimulusHash { get; }
    public JsonElement? Input { get; }
    public string Reason { get; }
    public RuntimeTypedTriggerDeliveryMetadata? TriggerDelivery { get; }
    public TestRunDeliveryReceipt? TestRunDelivery { get; }
}

/// <summary>
/// Provider-authored delivery identity carried with a typed bookmark resume. It augments an already
/// resolved bookmark and never grants start authority or bypasses stimulus-provider recognition.
/// </summary>
public sealed record RuntimeTypedTriggerDeliveryMetadata
{
    public RuntimeTypedTriggerDeliveryMetadata(
        string deliveryId,
        ValueTypeDescriptor payloadType,
        string providerId,
        DateTimeOffset receivedAt,
        string deduplicationKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deliveryId);
        ArgumentNullException.ThrowIfNull(payloadType);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(deduplicationKey);

        DeliveryId = deliveryId;
        PayloadType = payloadType;
        ProviderId = providerId;
        ReceivedAt = receivedAt;
        DeduplicationKey = deduplicationKey;
    }

    public string DeliveryId { get; }
    public ValueTypeDescriptor PayloadType { get; }
    public string ProviderId { get; }
    public DateTimeOffset ReceivedAt { get; }
    public string DeduplicationKey { get; }
}

public enum BookmarkResumeDispatchStatus
{
    Dispatched,
    Duplicate,
    Rejected,
    Deferred,
    NotFound,
    Ambiguous,
    WorkflowExecutionMissing,
    ExecutableMissing,
    ResumeResolutionFailed
}
