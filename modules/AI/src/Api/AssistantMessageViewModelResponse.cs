using System.Text.Json.Serialization;
using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Api;

/// <summary>A recorded message, as the session's owner reads it back.</summary>
internal sealed record AssistantMessageViewModelResponse(string Id, string Role, string Content, string Status)
{
    /// <summary>Preview: the policy revision the message was accepted under, when the session has revisions.</summary>
    public long? AcceptedPolicyRevision { get; init; }

    /// <summary>
    /// Preview (#3441): the policy the message was accepted under; omitted when none was recorded. Revisions are per session, so a
    /// reopened session reads each message's mode from here and not from a revision number seen elsewhere.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AssistantSessionPolicyResponse? AcceptedPolicy { get; init; }

    /// <summary>Preview: why a cancelled message stopped (<c>interrupted</c>, <c>withdrawn</c> or <c>user-stop</c>); absent otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StatusReason { get; init; }

    public static AssistantMessageViewModelResponse From(AssistantMessage message) => new(message.Id, message.Role.ToWireName(), message.Content, message.Status.ToWireName())
    {
        AcceptedPolicyRevision = message.AcceptedPolicy?.Revision,
        AcceptedPolicy = message.AcceptedPolicy is { } policy ? AssistantSessionPolicyResponse.From(policy) : null,
        StatusReason = message.StatusReason
    };
}
