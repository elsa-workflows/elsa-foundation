using System.Text.Json;
using Elsa.Weaver.Core.Tools;

namespace Elsa.Weaver.Core.Context;

public sealed record WeaverContextAttachment(
    string Id,
    string Source,
    string? SourceId,
    string Label,
    string ContentType,
    WeaverContextSensitivity Sensitivity,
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
            throw new JsonException("Weaver context content must be defined JSON.");
        return value?.Clone();
    }

    /// <summary>Original source identity stamped by installed admission, never accepted from caller transport.</summary>
    public string? ContributorId { get; init; }
    public string ModuleId { get; init; } = string.Empty;
    public string SchemaVersion { get; init; } = "1";
    public WeaverResourceTarget? Target { get; init; }
    public WeaverContextOrigin Origin { get; init; } = WeaverContextOrigin.ResourceData;
    public WeaverClientBinding? Client { get; init; }
    public IReadOnlyCollection<string> WeaverScopes { get; init; } = [];
}

public enum WeaverContextSensitivity
{
    Public = 0,
    Internal = 1,
    Sensitive = 2,
    SecretRedacted = 3,
    Secret = 4
}

public enum WeaverContextOrigin
{
    ClientSnapshot,
    ResourceData,
    AuthoritativeRead,
    InstalledGuidance
}

/// <summary>Caller attribution retained through admission; these fields never grant tool authority.</summary>
public sealed record WeaverPromptSource(string? ModuleId, string? ActionId, string? Label);
