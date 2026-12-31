using System.Text.Json.Serialization;

namespace Elsa.AI.Api.Sessions;

internal sealed record AssistantCreateSessionResponse(
    string SessionId,
    string Status,
    string? Title,
    IReadOnlyCollection<AssistantContextAttachmentResponse> ContextAttachments)
{
    /// <summary>Preview: the policy the session starts with; absent only when the installed services can't read it back.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AssistantSessionPolicyResponse? Policy { get; init; }
}
