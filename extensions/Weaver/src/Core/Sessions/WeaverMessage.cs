using Elsa.Weaver.Core.Context;
using Elsa.Weaver.Core.Policy;
using Elsa.Weaver.Core.Tools;

namespace Elsa.Weaver.Core.Sessions;

public sealed record WeaverMessage(
    string Id,
    string SessionId,
    WeaverRole Role,
    string Content,
    WeaverMessageStatus Status,
    string? CapabilityId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    WeaverError? Error,
    IReadOnlyCollection<string> ContextAttachmentIds,
    IReadOnlyCollection<string> ProposalIds,
    IReadOnlyCollection<WeaverContextAttachment> Context)
{
    public string? RequestId { get; init; }
    public WeaverPromptSource? Source { get; init; }
    public WeaverClientBinding? Client { get; init; }
    public string? PromptMode { get; init; }
    public string? DeliveryFingerprint { get; init; }
    /// <summary>Observed tool outcomes whose current disclosure must be established before transcript reuse.</summary>
    public IReadOnlyList<WeaverToolResult> ToolResults { get; init; } = [];
    /// <summary>The engine tracks this message and the resource/result disclosures of its turn.</summary>
    public bool HasDisclosureProvenance { get; init; }
    /// <summary>Complete immutable disclosure snapshots behind generated transcript content; null denotes an older/incomplete journal.</summary>
    public IReadOnlyList<WeaverDisclosureSnapshot>? DisclosureHistory { get; init; }
    /// <summary>
    /// Preview: the frozen session policy and revision current when the owning store accepted this message.
    /// A later policy change never relabels it; null when the installed store does not own policy revisions.
    /// </summary>
    public WeaverSessionPolicyState? AcceptedPolicy { get; init; }
    /// <summary>
    /// Preview: why a <see cref="WeaverMessageStatus.Cancelled"/> message stopped: <c>interrupted</c> (the process
    /// stopped while it streamed), <c>withdrawn</c> (the owner withdrew a prompt that never started) or
    /// <c>user-stop</c>. Null for any other status and for older records.
    /// </summary>
    public string? StatusReason { get; init; }
}

public enum WeaverMessageStatus
{
    Pending,
    Streaming,
    Completed,
    Failed,
    Cancelled
}

public enum WeaverRole
{
    User,
    Assistant,
    System,
    Tool,
    Progress,
    Error
}

public sealed record WeaverMessageCreateRequest(
    WeaverRole Role,
    string Content,
    WeaverMessageStatus Status,
    string? CapabilityId,
    IReadOnlyCollection<string> ContextAttachmentIds,
    IReadOnlyCollection<WeaverContextAttachment> Context)
{
    public string? RequestId { get; init; }
    public WeaverPromptSource? Source { get; init; }
    public WeaverClientBinding? Client { get; init; }
    public string? PromptMode { get; init; }
    public string? DeliveryFingerprint { get; init; }
    public IReadOnlyList<WeaverToolResult> ToolResults { get; init; } = [];
    public bool HasDisclosureProvenance { get; init; }
    /// <summary>Complete disclosure dependencies for generated content, preserved unchanged by the owning session store.</summary>
    public IReadOnlyList<WeaverDisclosureSnapshot>? DisclosureHistory { get; init; }
    /// <summary>
    /// Preview: the policy revision read when this delivery was authorized. An owning store refuses the
    /// insertion with <see cref="WeaverSessionPolicyChangedException"/> when the revision moved meanwhile.
    /// </summary>
    public long? ExpectedPolicyRevision { get; init; }
}
