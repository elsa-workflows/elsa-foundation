namespace Elsa.AI.Api.Sessions;

internal sealed class AssistantCreateSessionRequest
{
    public string? ConversationId { get; set; }
    public IReadOnlyDictionary<string, string>? Metadata { get; set; }
    public string? Mode { get; set; }

    /// <summary>
    /// The autonomy to start with: <c>manual</c>, <c>auto-read-only</c> or <c>full-auto</c>. The server lowers it to the
    /// deployment's ceiling, and uses the deployment's default for anything else.
    /// </summary>
    public string? AutonomyMode { get; set; }

    public AssistantSurfaceRequest? ActiveSurface { get; set; }
    public AssistantClientContextRequest? ClientContext { get; set; }

    /// <summary>Preview: the Studio backend the session belongs to. It only narrows the owner's session list.</summary>
    public string? Workspace { get; set; }

    /// <summary>Preview: the session this one continues past a limit. Only the link is recorded; nothing is carried over.</summary>
    public string? ContinuedFrom { get; set; }
}

internal sealed class AssistantClientContextRequest
{
    public string StudioVersion { get; init; } = string.Empty;
    public string SdkVersion { get; init; } = string.Empty;
    public IReadOnlyCollection<string> ModuleIds { get; init; } = [];
}
