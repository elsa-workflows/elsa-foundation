using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Validations.Internal;

/// <summary>
/// Iterative depth-first walker over an <see cref="ActivityNode"/> tree (root activities +
/// their nested activity-specific child slots). Iterative, not recursive — the .NET call stack is
/// never the bottleneck; <c>maxDepth</c> is a safety net against cyclic /
/// malformed Draft data.
/// </summary>
public sealed class ActivityTreeWalker(IActivityStructureService activityStructureService)
{
    /// <summary>Returns inputs consumed by ordinary properties or the owning structure, excluding unused catalog arguments.</summary>
    public IReadOnlyCollection<ArgumentState> EffectiveInputs(ActivityNode node) =>
        activityStructureService.ProjectInputs(node).ApplyToInputs(node.Inputs);

    /// <summary>
    /// The node's own inputs and those its structure owns (a Switch case condition), as publish compiles them, each with
    /// its finding path. A structure's input carries its own definition; the others are defined by the activity version.
    /// </summary>
    internal IEnumerable<(string Path, ArgumentState State, InputDefinition? Definition)> LocatedInputs(ActivityNode node)
    {
        var structure = activityStructureService.ProjectInputs(node);
        foreach (var input in node.Inputs.Where(input => !structure.ConsumedInputKeys.Contains(input.ReferenceKey, StringComparer.Ordinal)))
            yield return ($"{node.NodeId}/inputs/{input.ReferenceKey}", input, null);
        foreach (var input in structure.Inputs)
            if (input.State is { } state)
                yield return ($"{node.NodeId}/structure/{input.ReferenceKey}", state with { ReferenceKey = input.ReferenceKey }, input.Definition);
    }

    /// <summary>
    /// Yields every activity reachable from <paramref name="root"/> up to
    /// <paramref name="maxDepth"/>. Root is at depth 0; composed child activities are at depth
    /// 1; etc. Nodes beyond <paramref name="maxDepth"/> are silently skipped — the
    /// caller decides whether to surface that as a validation error.
    /// </summary>
    public IEnumerable<ActivityNode> Walk(ActivityNode? root, int maxDepth)
    {
        if (root is null)
            yield break;

        var stack = new Stack<(ActivityNode Node, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            var (node, depth) = stack.Pop();
            yield return node;

            if (depth >= maxDepth)
                continue;

            foreach (var child in activityStructureService.ProjectChildren(node).SelectMany(slot => slot.Activities))
                stack.Push((child, depth + 1));
        }
    }

}
