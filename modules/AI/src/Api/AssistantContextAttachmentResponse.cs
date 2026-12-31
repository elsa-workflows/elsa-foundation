using System.Text.Json;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Api;

internal sealed record AssistantContextAttachmentResponse(
    string Id,
    string Source,
    string? SourceId,
    string Label,
    string ContentType,
    string Sensitivity,
    string Scope,
    JsonElement? Content)
{
    public string ModuleId { get; init; } = string.Empty;
    public string SchemaVersion { get; init; } = "1";
    public AssistantResourceTarget? Target { get; init; }
    public AssistantContextOrigin Origin { get; init; }
    public AssistantClientBinding? Client { get; init; }
    public IReadOnlyCollection<string> AssistantScopes { get; init; } = [];
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, string> References { get; init; } = new Dictionary<string, string>();

    public static AssistantContextAttachmentResponse From(AssistantContextAttachment attachment) => new(
        attachment.Id,
        attachment.Source,
        attachment.SourceId,
        attachment.Label,
        attachment.ContentType,
        attachment.Sensitivity.ToWireName(),
        attachment.Scope,
        attachment.Content?.Clone())
    {
        ModuleId = attachment.ModuleId,
        SchemaVersion = attachment.SchemaVersion,
        Target = attachment.Target,
        Origin = attachment.Origin,
        Client = attachment.Client,
        AssistantScopes = attachment.AssistantScopes,
        Summary = attachment.Summary,
        References = attachment.References
    };
}
