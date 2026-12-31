using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Prompts;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Api.Messages;

internal sealed record AssistantMessageAcceptedResponse(AssistantAcceptedMessageResponse Message, IReadOnlyCollection<AssistantViolation> Warnings)
{
    public static AssistantMessageAcceptedResponse From(AssistantAcceptedPrompt accepted) =>
        new(AssistantAcceptedMessageResponse.From(accepted.Message), accepted.Warnings);
}

/// <summary>
/// The accepted message, with the policy it was accepted under in its public shape. The client never receives denied capabilities,
/// admitted context kinds, sensitivity ceilings or retention labels.
/// </summary>
internal sealed record AssistantAcceptedMessageResponse(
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
    public IReadOnlyList<AssistantToolResult> ToolResults { get; init; } = [];
    public bool HasDisclosureProvenance { get; init; }
    public IReadOnlyList<AssistantDisclosureSnapshot>? DisclosureHistory { get; init; }

    /// <summary>Preview: the policy the message was accepted under, or null when none was recorded.</summary>
    public AssistantSessionPolicyResponse? AcceptedPolicy { get; init; }

    /// <summary>Preview: why a cancelled message stopped (<c>interrupted</c>, <c>withdrawn</c> or <c>user-stop</c>).</summary>
    public string? StatusReason { get; init; }

    public static AssistantAcceptedMessageResponse From(AssistantMessage message) => new(
        message.Id,
        message.SessionId,
        message.Role,
        message.Content,
        message.Status,
        message.CapabilityId,
        message.CreatedAt,
        message.CompletedAt,
        message.Error,
        message.ContextAttachmentIds,
        message.ProposalIds,
        message.Context)
    {
        RequestId = message.RequestId,
        Source = message.Source,
        Client = message.Client,
        PromptMode = message.PromptMode,
        DeliveryFingerprint = message.DeliveryFingerprint,
        ToolResults = message.ToolResults,
        HasDisclosureProvenance = message.HasDisclosureProvenance,
        DisclosureHistory = message.DisclosureHistory,
        AcceptedPolicy = message.AcceptedPolicy is { } policy ? AssistantSessionPolicyResponse.From(policy) : null,
        StatusReason = message.StatusReason
    };
}
