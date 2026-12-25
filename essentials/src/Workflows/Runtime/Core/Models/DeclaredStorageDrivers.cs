namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Finds every storage driver a compiled node tree names, so an artifact states what a host must register to run it.</summary>
internal static class DeclaredStorageDrivers
{
    public static IEnumerable<RuntimeStorageDriverRequirement> Of(IEnumerable<ExecutableNode> nodes) =>
        nodes.SelectMany(node => node.OutputCaptures.Values.Select(capture => capture.StorageDriverKey).Concat(ScopeDrivers(node.Structure)))
            .Select(key => new RuntimeStorageDriverRequirement(key));

    private static IEnumerable<string> ScopeDrivers(ExecutableActivityStructure? structure) =>
        (structure?.ScopeDeclarations ?? []).Select(declaration => declaration.StorageDriverKey).OfType<string>();
}
