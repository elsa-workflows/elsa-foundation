using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Graph.Models;

public sealed record FlowchartConnectionMetadata
{
    [JsonConstructor]
    public FlowchartConnectionMetadata(
        string? policyKind = null,
        string? label = null,
        bool isDefault = false,
        IReadOnlyDictionary<string, string>? configuration = null)
    {
        PolicyKind = string.IsNullOrWhiteSpace(policyKind) ? null : policyKind.Trim();
        Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        IsDefault = isDefault;
        Configuration = configuration ?? new Dictionary<string, string>();
    }

    [JsonPropertyName("policyKind")]
    public string? PolicyKind { get; init; }
    [JsonPropertyName("label")]
    public string? Label { get; init; }
    [JsonPropertyName("isDefault")]
    public bool IsDefault { get; init; }
    [JsonPropertyName("configuration")]
    public IReadOnlyDictionary<string, string> Configuration { get; init; }
}
