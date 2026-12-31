namespace Elsa.Workflows.Engine.Model;

/// <summary>Where a run of a workflow can begin.</summary>
internal static class NativeStartTriggers
{
    /// <summary>
    /// Where a run begins: the root, a composite's declared start children, or an entry of the Flowchart. A child that a
    /// connection leads to is no entry: a loop that comes back to it would wait there on the start route's own key, and no
    /// request could reach that wait.
    /// </summary>
    internal static IEnumerable<Node> StartsOf(Node root)
    {
        if (root.Children.Count == 0) return [root];
        return root.Type == typeof(HostedComposite)
            ? root.CompositeDirectStarts.Concat(root.CompositeStartChildren.SelectMany(StartsOf))
            : [root];
    }

    internal static IEnumerable<Node> RecurrenceStartsOf(Node root)
    {
        yield return root;
        foreach (var (child, descends) in RecurrenceChildren(root))
        {
            if (!descends) yield return child;
            else foreach (var entry in RecurrenceStartsOf(child)) yield return entry;
        }
    }

    internal static Node? BlockingRecurrenceComposite(Workflow workflow, Node trigger)
    {
        var path = new Stack<Node>();
        for (var node = trigger; workflow.Parents.TryGetValue(node.Id, out var parent); node = parent)
            path.Push(node);

        var composite = workflow.Root;
        while (path.TryPop(out var child))
        {
            if (!RecurrenceChildren(composite).Any(entry => entry.Child == child && (entry.Descends || path.Count == 0)))
                return composite;
            composite = child;
        }
        return null;
    }

    // Some composite entries admit a direct trigger without opening a start path through that child.
    private static IEnumerable<(Node Child, bool Descends)> RecurrenceChildren(Node node) =>
        node.CompositeDirectStarts.Select(child => (child, false))
            .Concat(node.CompositeStartChildren.Concat(node.CompositeScheduledStartPaths).Select(child => (child, true)));
}
