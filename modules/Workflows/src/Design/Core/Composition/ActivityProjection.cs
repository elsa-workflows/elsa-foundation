using System.Text.Json;
using Elsa.Activities.Composition;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Core.Composition;

/// <summary>One placement. Two calls to the same activity version may have different inputs and ancestors.</summary>
public sealed record Occurrence(
    ActivityNode Node, ActivityVersionKey? Contract, string? DefinitionId, string Path, string? Slot,
    IReadOnlyList<Occurrence> Children, string? IncompleteReason) : ICharacteristicInputs
{
    public string? TypeKey => Contract?.TypeKey;

    public bool? Boolean(string key, bool? whenMissing = null)
    {
        var bindings = Node.Inputs.Where(input => input.ReferenceKey == key).Take(2).ToArray();
        if (bindings.Length == 0) return whenMissing;
        if (bindings.Length != 1) return null;
        var input = bindings[0];
        if (input.Conversion is not null || input.EvaluatorType is not null ||
            !(string.IsNullOrEmpty(input.Value.ExpressionType) ||
              string.Equals(input.Value.ExpressionType, "Literal", StringComparison.OrdinalIgnoreCase)))
            return null;
        return input.Value.Value?.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }
}

/// <summary>Read the authored tree once. Placement rules need even the branches that never execute.</summary>
public sealed class ActivityProjection(IActivityStructureService structures, IActivityDefinitionLookup catalog)
{
    public Task<Occurrence> ReadAsync(ActivityNode root, CancellationToken cancellationToken = default) =>
        ReadBoundAsync(root, version => new ActivityVersionKey(version.Definition.ActivityTypeKey, version.Version), cancellationToken);

    public Task<Occurrence> ReadBoundAsync(ActivityNode root, Func<IActivityDefinitionVersion, ActivityVersionKey?> bind,
        CancellationToken cancellationToken)
    {
        var versions = new Dictionary<string, (string? DefinitionId, ActivityVersionKey? Contract)>(StringComparer.Ordinal);
        return Visit(root, root.NodeId, null, 0);

        async Task<Occurrence> Visit(ActivityNode node, string path, string? slot, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string? DefinitionId, ActivityVersionKey? Contract) binding = default;
            var id = node.ActivityVersionId;
            if (!string.IsNullOrWhiteSpace(id) && !versions.TryGetValue(id, out binding))
            {
                var version = await catalog.FindVersion(id, cancellationToken);
                if (version != null && version.Id == id)
                    binding = (version.DefinitionId, bind(version));
                versions[id] = binding;
            }

            var children = new List<Occurrence>();
            string? incomplete = null;
            if (node.Structure is { } structure)
            {
                if (depth >= 64)
                    incomplete = "Activity nesting limit reached.";
                else if (!structures.HasHandler(structure))
                    incomplete = $"Missing structure handler for {structure.Kind} {structure.SchemaVersion}.";
                else
                    foreach (var group in structures.ProjectChildren(node))
                    foreach (var child in group.Activities)
                        children.Add(await Visit(child, $"{path}/{group.Name}/{child.NodeId}", group.Name, depth + 1));
            }

            return new(node, binding.Contract, binding.DefinitionId, path, slot,
                children.AsReadOnly(), incomplete);
        }
    }
}
