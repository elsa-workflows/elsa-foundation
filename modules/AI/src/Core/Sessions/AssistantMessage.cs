using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Sessions;

public sealed record AssistantMessage(
    string Id,
    string SessionId,
    AssistantMessageRole Role,
    string Content,
    AssistantMessageStatus Status,
    string? CapabilityId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    AssistantError? Error,
    IReadOnlyCollection<string> ContextAttachmentIds,
    IReadOnlyCollection<string> ProposalIds,
    IReadOnlyCollection<AssistantContextAttachment> Context)
{
    public string? RequestId { get; init; }
    public AssistantPromptSource? Source { get; init; }
    public AssistantClientBinding? Client { get; init; }
    public string? PromptMode { get; init; }
    public string? DeliveryFingerprint { get; init; }
    /// <summary>Observed tool outcomes whose current disclosure must be established before transcript reuse.</summary>
    public IReadOnlyList<AssistantToolResult> ToolResults { get; init; } = [];
    /// <summary>The engine tracks this message and the resource/result disclosures of its turn.</summary>
    public bool HasDisclosureProvenance { get; init; }
    /// <summary>Complete immutable disclosure snapshots behind generated transcript content; null denotes an older/incomplete journal.</summary>
    public IReadOnlyList<AssistantDisclosureSnapshot>? DisclosureHistory { get; init; }
    /// <summary>
    /// Preview: the frozen session policy and revision current when the owning store accepted this message.
    /// A later policy change never relabels it; null when the installed store does not own policy revisions.
    /// </summary>
    public AssistantSessionPolicyState? AcceptedPolicy { get; init; }
    /// <summary>
    /// Preview: why a <see cref="AssistantMessageStatus.Cancelled"/> message stopped: <c>interrupted</c> (the process
    /// stopped while it streamed), <c>withdrawn</c> (the owner withdrew a prompt that never started) or
    /// <c>user-stop</c>. Null for any other status and for older records.
    /// </summary>
    public string? StatusReason { get; init; }
}

public enum AssistantMessageStatus
{
    Pending,
    Streaming,
    Completed,
    Failed,
    Cancelled
}

public enum AssistantMessageRole
{
    User,
    Assistant,
    System,
    Tool,
    Progress,
    Error
}

public sealed record AssistantMessageCreateRequest(
    AssistantMessageRole Role,
    string Content,
    AssistantMessageStatus Status,
    string? CapabilityId,
    IReadOnlyCollection<string> ContextAttachmentIds,
    IReadOnlyCollection<AssistantContextAttachment> Context)
{
    public string? RequestId { get; init; }
    public AssistantPromptSource? Source { get; init; }
    public AssistantClientBinding? Client { get; init; }
    public string? PromptMode { get; init; }
    public string? DeliveryFingerprint { get; init; }
    public IReadOnlyList<AssistantToolResult> ToolResults { get; init; } = [];
    public bool HasDisclosureProvenance { get; init; }
    /// <summary>Complete disclosure dependencies for generated content, preserved unchanged by the owning session store.</summary>
    public IReadOnlyList<AssistantDisclosureSnapshot>? DisclosureHistory { get; init; }
    /// <summary>
    /// Preview: the policy revision read when this delivery was authorized. An owning store refuses the
    /// insertion with <see cref="AssistantSessionPolicyChangedException"/> when the revision moved meanwhile.
    /// </summary>
    public long? ExpectedPolicyRevision { get; init; }
}
