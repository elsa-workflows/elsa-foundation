using System.Text.Json;
using Elsa.AI.Core.Context;

namespace Elsa.AI.Core.Prompts;

/// <summary>A user's prompt with everything the client sent along. None of it grants authority.</summary>
public sealed record AssistantPrompt(string Content)
{
    /// <summary>The client's identity of this delivery, so a retry is recognized. Without one every delivery is a new prompt.</summary>
    public string? RequestId { get; init; }

    /// <summary>Identifies the delivered input. A repeated <see cref="RequestId"/> with another fingerprint is refused, so a prompt with an identity needs one.</summary>
    public string? Fingerprint { get; init; }

    public AssistantPromptSource? Source { get; init; }
    public string? PromptMode { get; init; }
    public IReadOnlyCollection<string> CapabilityIds { get; init; } = [];

    /// <summary>Attachments the session already holds and this prompt uses again.</summary>
    public IReadOnlyCollection<string> RetainedContextIds { get; init; } = [];

    /// <summary>New attachments. Installed sources decide which of them the prompt may carry.</summary>
    public IReadOnlyCollection<AssistantContextAttachment> Context { get; init; } = [];

    /// <summary>Where the user is now; the surface the session was opened on when absent.</summary>
    public AssistantPromptSurface? Surface { get; init; }
}

/// <summary>The screen a prompt was sent from. It is a hint for context sources, never the target of an operation.</summary>
public sealed record AssistantPromptSurface(string Route, string? ResourceType = null, string? ResourceId = null, JsonElement? Selection = null);
