using Elsa.AI.Core.Policy;

namespace Elsa.AI.Core.Sessions;

public sealed record AssistantSession(
    string Id,
    string? Title,
    string TenantId,
    string ActorId,
    string ConversationId,
    string ProviderId,
    string Mode,
    AssistantPolicy Policy,
    AssistantSessionStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt,
    IReadOnlyDictionary<string, string> Metadata)
{
    /// <summary>
    /// Preview: the owning session store's revision of <see cref="Policy"/>, or null when the installed
    /// store does not own conditional policy updates.
    /// </summary>
    public long? PolicyRevision { get; init; }
    /// <summary>Preview: the workspace stamped when the session was created. It only narrows owner-scoped lists.</summary>
    public string? Workspace { get; init; }
    /// <summary>Preview: the session this one was created to continue past a limit; nothing else is carried over.</summary>
    public string? ContinuedFrom { get; init; }
    /// <summary>
    /// Preview: the documented session limit this session reached (<c>snapshots</c> or <c>bytes</c>, as
    /// <see cref="AssistantError.Limit"/> names it), or null. Recorded when a turn is refused at the limit, so a reopened
    /// session shows the limit and its continuation before another prompt is refused.
    /// </summary>
    public string? LimitReached { get; init; }
}

public enum AssistantSessionStatus
{
    Active,
    Completed,
    Cancelled,
    Failed,
    Expired
}

public sealed record AssistantSessionCreateRequest(
    string TenantId,
    string ActorId,
    string ConversationId,
    string ProviderId,
    string Mode,
    string? Title,
    AssistantPolicy? Policy,
    IReadOnlyDictionary<string, string> Metadata)
{
    /// <summary>Preview: the longest <see cref="Workspace"/> a session records, in characters.</summary>
    public const int MaxWorkspaceLength = 256;

    /// <summary>Preview: the longest <see cref="ContinuedFrom"/> link a session records, in characters.</summary>
    public const int MaxContinuedFromLength = 128;

    /// <summary>Preview: the workspace to stamp on the new session. It only narrows owner-scoped lists.</summary>
    public string? Workspace { get; init; }
    /// <summary>Preview: the session this one continues past a limit. Only the link is recorded.</summary>
    public string? ContinuedFrom { get; init; }
}
