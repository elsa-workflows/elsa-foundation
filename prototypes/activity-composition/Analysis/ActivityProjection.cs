using Elsa.Activities.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;

namespace Innovation.ActivityComposition;

/// <summary>One placement. Two calls to the same activity version may have different inputs and ancestors.</summary>
public sealed record Occurrence(
    ActivityNode Node, ActivityContract? Contract, string? DefinitionId, string Path, string? Slot,
    IReadOnlyList<Occurrence> Children, string? IncompleteReason)
{
    public string? TypeKey => Contract?.TypeKey;
}

/// <summary>Read the authored tree once. Placement rules need even the branches that never execute.</summary>
public sealed class ActivityProjection(IActivityStructureService structures, IActivityDefinitionLookup catalog)
{
    public Task<Occurrence> ReadAsync(ActivityNode root, CancellationToken cancellationToken = default)
    {
        var versions = new Dictionary<string, IActivityDefinitionVersion?>(StringComparer.Ordinal);
        return Visit(root, root.NodeId, null, 0);

        async Task<Occurrence> Visit(ActivityNode node, string path, string? slot, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IActivityDefinitionVersion? version = null;
            var id = node.ActivityVersionId;
            if (!string.IsNullOrWhiteSpace(id) && !versions.TryGetValue(id, out version))
                versions[id] = version = await catalog.FindVersion(id, cancellationToken);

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

            var contract = version is null ? null : new ActivityContract(version.Definition.ActivityTypeKey, version.Version);
            return new(node, contract, version?.DefinitionId, path, slot,
                children.AsReadOnly(), incomplete);
        }
    }
}
