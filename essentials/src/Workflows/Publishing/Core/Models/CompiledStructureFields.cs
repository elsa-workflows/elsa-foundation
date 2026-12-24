using System.Text.Json;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Core.Models;

/// <summary>
/// Projects compiled declarations beside the module structure. Historical wire formats retain their frozen encoding.
/// </summary>
public static class CompiledStructureFields
{
    /// <summary>
    /// The keys of the iteration values a loop node declares for its body (spec 1222 FR-004a), such as For's
    /// <c>index</c>. The loop supplies their values on each pass, so they are not variable declarations; read admission
    /// uses them to accept a body read pinned to the loop node, including inside a placed reusable body (#5849).
    /// </summary>
    public const string IterationValues = ExecutableActivityStructure.PublishedIterationValuesProperty;

    /// <summary>Whether this structure version uses the frozen encoding for its compiled declarations.</summary>
    public static bool UsesLegacyScopeEncoding(ActivityNodeStructure structure) =>
        structure.SchemaVersion == "1.0.0" &&
        structure.Kind is "elsa.sequence.structure" or "elsa.flowchart.structure" or "elsa.bpmn.structure";

    /// <summary>Combines the module payload with the declarations produced by its structure handler.</summary>
    public static ExecutableActivityStructure Compile(ActivityNodeStructure structure,
        IReadOnlyList<RuntimeVariableDeclaration> declarations, IReadOnlyList<string> iterationValues, JsonSerializerOptions serializer,
        JsonElement? legacyDeclarations = null)
    {
        var payload = structure.Payload;
        var hasVariables = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("variables", out _);
        var compiledScopes = !UsesLegacyScopeEncoding(structure) && (declarations.Count != 0 || hasVariables) ? declarations : null;
        if (payload.ValueKind == JsonValueKind.Object &&
            (legacyDeclarations is not null || iterationValues.Count != 0 || payload.TryGetProperty(IterationValues, out _)))
        {
            var fields = payload.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
            if (legacyDeclarations is { } retained)
                fields["variables"] = retained;
            fields.Remove(IterationValues);
            if (iterationValues.Count != 0)
                fields[IterationValues] = JsonSerializer.SerializeToElement(iterationValues, serializer);
            payload = JsonSerializer.SerializeToElement(fields, serializer);
        }
        return new(structure.Kind, structure.SchemaVersion, payload) { ScopeDeclarations = compiledScopes };
    }
}
