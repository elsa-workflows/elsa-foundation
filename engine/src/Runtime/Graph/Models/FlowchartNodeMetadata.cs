using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Graph.Models;

public sealed record FlowchartNodeMetadata
{
    [JsonConstructor]
    public FlowchartNodeMetadata(string? policyKind = null, IReadOnlyDictionary<string, string>? configuration = null)
    {
        PolicyKind = string.IsNullOrWhiteSpace(policyKind) ? null : policyKind.Trim();
        Configuration = configuration ?? new Dictionary<string, string>();
    }

    [JsonPropertyName("policyKind")]
    public string? PolicyKind { get; init; }
    [JsonPropertyName("configuration")]
    public IReadOnlyDictionary<string, string> Configuration { get; init; }
}
