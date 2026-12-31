using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Prompts;
using Elsa.AI.Core.Tools;
using Elsa.Serialization.Core;

namespace Elsa.AI.Api.Messages;

/// <summary>
/// A prompt as the client sends it. Its hash is stored to recognize a repeated delivery, so its members and their value when left out,
/// which is null, are part of stored data.
/// </summary>
internal sealed class AssistantMessageRequest
{
    /// <summary>Not used: the route names the session. The name differs from the route value to keep the fingerprint free of it.</summary>
    [JsonPropertyName("sessionId")]
    public string? SentSessionId { get; set; }

    public string? Message { get; set; }
    public string? Content { get; set; }
    public string? Role { get; set; }
    public string? Mode { get; set; }
    public IReadOnlyCollection<string>? ContextAttachmentIds { get; set; }
    public IReadOnlyCollection<AssistantContextAttachmentRequest>? ContextAttachments { get; set; }
    public string? CapabilityId { get; set; }
    public IReadOnlyCollection<string>? RequestedCapabilities { get; set; }
    public string? RequestId { get; set; }
    public AssistantPromptSource? Source { get; set; }
    public string? PromptMode { get; set; }

    /// <summary>The user's current screen. It is an untrusted hint, never the target of an operation.</summary>
    public AssistantSurfaceRequest? ActiveSurface { get; set; }

    public AssistantPrompt ToPrompt() => new((string.IsNullOrWhiteSpace(Content) ? Message : Content) ?? string.Empty)
    {
        RequestId = RequestId,
        Fingerprint = JsonHashInput.Hash(this).ToUpperInvariant(),
        Source = Source,
        PromptMode = PromptMode,
        CapabilityIds = RequestedCapabilities is { Count: > 0 } requested ? requested : string.IsNullOrWhiteSpace(CapabilityId) ? [] : [CapabilityId],
        RetainedContextIds = ContextAttachmentIds ?? [],
        Context = ContextAttachments?.Select(x => x.ToAttachment()).ToList() ?? [],
        Surface = ActiveSurface is { } surface ? new(surface.Route, surface.ResourceType, surface.ResourceId, surface.Selection) : null
    };
}

internal sealed class AssistantContextAttachmentRequest
{
    public string Id { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Sensitivity { get; init; } = "internal";
    public string Summary { get; init; } = string.Empty;

    /// <summary>
    /// Structured input of the module that owns the attachment. Installed sources admit its schema, bound its content and establish
    /// where it came from before a provider sees it; client metadata never grants authority.
    /// </summary>
    public JsonElement? Content { get; init; }

    public IReadOnlyDictionary<string, string> References { get; init; } = new Dictionary<string, string>();
    public string Source { get; init; } = string.Empty;
    public string? SourceId { get; init; }
    public string Label { get; init; } = string.Empty;
    public string ContentType { get; init; } = string.Empty;
    public string Scope { get; init; } = "selection";
    public string ModuleId { get; init; } = string.Empty;
    public string SchemaVersion { get; init; } = "1";
    public AssistantResourceTarget? Target { get; init; }
    public AssistantClientBinding? Client { get; init; }

    public AssistantContextAttachment ToAttachment() => new(
        Id,
        string.IsNullOrWhiteSpace(Source) ? Kind : Source,
        SourceId,
        string.IsNullOrWhiteSpace(Label) ? DisplayName : Label,
        string.IsNullOrWhiteSpace(ContentType) ? Kind : ContentType,
        AssistantWireNames.ParseSensitivity(Sensitivity),
        Scope,
        Summary,
        Content is { } content ? content.Clone() : JsonConversionContract.SerializeToElement(Summary),
        References)
    {
        ModuleId = ModuleId,
        SchemaVersion = SchemaVersion,
        Target = Target,
        Client = Client,
        Origin = AssistantContextOrigin.ClientSnapshot,
        AssistantScopes = []
    };
}
