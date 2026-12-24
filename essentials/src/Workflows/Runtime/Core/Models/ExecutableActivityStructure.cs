using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// Activity-owned compiled structure for one executable node.
/// </summary>
/// <remarks>
/// Runtime core stores and round-trips the generic shape. The owning activity module
/// owns the kind name, schema version, payload, and consistency rules against child
/// projections.
/// </remarks>
public sealed record ExecutableActivityStructure
{
    /// <summary>The reserved property for the iteration variable names projected by publication.</summary>
    public const string PublishedIterationValuesProperty = "iterationValues";

    public ExecutableActivityStructure(string kind, string schemaVersion, JsonElement payload)
    {
        if (string.IsNullOrWhiteSpace(kind))
            throw new ArgumentException("An executable activity structure kind is required.", nameof(kind));
        if (string.IsNullOrWhiteSpace(schemaVersion))
            throw new ArgumentException("An executable activity structure schema version is required.", nameof(schemaVersion));
        if (payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            throw new ArgumentException("An executable activity structure payload is required.", nameof(payload));

        Kind = kind;
        SchemaVersion = schemaVersion;
        Payload = payload.Clone();
    }

    public string Kind { get; }
    public string SchemaVersion { get; }
    public JsonElement Payload { get; }

    private readonly IReadOnlyList<RuntimeVariableDeclaration>? _scopeDeclarations;

    /// <summary>The published engine declarations owned by this executable occurrence. Null denotes no separate declaration field, including retained legacy structures.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RuntimeVariableDeclaration>? ScopeDeclarations
    {
        get => _scopeDeclarations;
        init => _scopeDeclarations = value is null ? null : Array.AsReadOnly(value.ToArray());
    }
}
