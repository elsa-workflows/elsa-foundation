using System.Text.Json;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Context;

public sealed record AssistantContextAttachment(
    string Id,
    string Source,
    string? SourceId,
    string Label,
    string ContentType,
    AssistantContextSensitivity Sensitivity,
    string Scope,
    string Summary,
    JsonElement? Content,
    IReadOnlyDictionary<string, string> References)
{
    private JsonElement? _content = SnapshotContent(Content);
    public JsonElement? Content
    {
        get => _content;
        init => _content = SnapshotContent(value);
    }

    private static JsonElement? SnapshotContent(JsonElement? value)
    {
        if (value is { ValueKind: JsonValueKind.Undefined })
            throw new JsonException("Assistant context content must be defined JSON.");
        return value?.Clone();
    }

    /// <summary>Original source identity stamped by installed admission, never accepted from caller transport.</summary>
    public string? ContributorId { get; init; }
    public string ModuleId { get; init; } = string.Empty;
    public string SchemaVersion { get; init; } = "1";
    public AssistantResourceTarget? Target { get; init; }
    public AssistantContextOrigin Origin { get; init; } = AssistantContextOrigin.ResourceData;
    public AssistantClientBinding? Client { get; init; }
    public IReadOnlyCollection<string> AssistantScopes { get; init; } = [];
}

public enum AssistantContextSensitivity
{
    Public = 0,
    Internal = 1,
    Sensitive = 2,
    SecretRedacted = 3,
    Secret = 4
}

public enum AssistantContextOrigin
{
    ClientSnapshot,
    ResourceData,
    AuthoritativeRead,
    InstalledGuidance
}

/// <summary>Caller attribution retained through admission; these fields never grant tool authority.</summary>
public sealed record AssistantPromptSource(string? ModuleId, string? ActionId, string? Label);
