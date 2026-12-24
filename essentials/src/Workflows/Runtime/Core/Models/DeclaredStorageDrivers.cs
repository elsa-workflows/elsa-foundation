using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Finds every storage driver a compiled node tree names, so an artifact states what a host must register to run it.</summary>
internal static class DeclaredStorageDrivers
{
    public static IEnumerable<RuntimeStorageDriverRequirement> Of(IEnumerable<ExecutableNode> nodes) =>
        nodes.SelectMany(node => node.OutputCaptures.Values.Select(capture => capture.StorageDriverKey).Concat(ScopeDrivers(node.Structure)))
            .Select(key => new RuntimeStorageDriverRequirement(key));

    private static IEnumerable<string> ScopeDrivers(ExecutableActivityStructure? structure)
    {
        if (structure is null) return [];
        if (structure.ScopeDeclarations is { } declarations) return declarations.Select(declaration => declaration.StorageDriverKey).OfType<string>();
        return structure.Payload.ValueKind == JsonValueKind.Object &&
               structure.Payload.TryGetProperty("variables", out var variables) && variables.ValueKind == JsonValueKind.Array
            ? variables.EnumerateArray()
                .Select(variable => variable.ValueKind == JsonValueKind.Object && variable.TryGetProperty("storageDriverKey", out var key) ? key.GetString() : null)
                .OfType<string>()
            : [];
    }
}
