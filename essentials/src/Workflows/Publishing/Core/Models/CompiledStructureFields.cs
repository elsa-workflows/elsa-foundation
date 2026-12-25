using System.Text.Json;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Core.Models;

/// <summary>
/// Projects compiled declarations beside the module structure.
/// </summary>
public static class CompiledStructureFields
{
    /// <summary>
    /// The keys of the iteration values a loop node declares for its body (spec 1222 FR-004a), such as For's
    /// <c>index</c>. The loop supplies their values on each pass, so they are not variable declarations; read admission
    /// uses them to accept a body read pinned to the loop node, including inside a placed reusable body (#5849).
    /// </summary>
    public const string IterationValues = ExecutableActivityStructure.PublishedIterationValuesProperty;

    /// <summary>Combines the module payload with the declarations produced by its structure handler.</summary>
    public static ExecutableActivityStructure Compile(ActivityNodeStructure structure,
        IReadOnlyList<RuntimeVariableDeclaration> declarations, IReadOnlyList<string> iterationValues, JsonSerializerOptions serializer)
    {
        var payload = structure.Payload;
        if (payload.ValueKind == JsonValueKind.Object &&
            (iterationValues.Count != 0 || payload.TryGetProperty(IterationValues, out _)))
        {
            var fields = payload.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
            fields.Remove(IterationValues);
            if (iterationValues.Count != 0)
                fields[IterationValues] = JsonSerializer.SerializeToElement(iterationValues, serializer);
            payload = JsonSerializer.SerializeToElement(fields, serializer);
        }
        return new(structure.Kind, structure.SchemaVersion, payload) { ScopeDeclarations = declarations.Count == 0 ? null : declarations };
    }
}
