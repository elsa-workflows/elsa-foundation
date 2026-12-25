namespace Kernel.Native;

/// <summary>Where a run of a workflow can begin.</summary>
internal static class NativeStartTriggers
{
    // The nodes a run of the root can begin at. In a Flowchart, a run triggered at a child begins there (the graph
    // engine's SelectEntryNode), so every child without an inbound connection is an entry, as the old core's start-path
    // rule has it. A child a connection leads to is not one, even when the engine falls back to it as the start node: a
    // loop that comes back to it would wait there on the start route's own key, and no request could reach that wait.
    // A graph the engine refuses has no entry; its run faults on its own.
    /// <summary>Where a run begins: the root, a composite's declared start children, or an entry of the Flowchart.</summary>
    internal static IEnumerable<Node> StartsOf(Node root, bool events = false)
    {
        if (root.Children.Count == 0) return [root];
        if (PrototypeCompositeShape.StartChildren(root) is { } standalone) return standalone;
        if (root.Type == typeof(HostedComposite))
            return root.CompositeDirectStarts.Concat(root.CompositeStartChildren.SelectMany(child => StartsOf(child, events)));
        return PrototypeCompositeShape.GraphEntries(root)?.DirectStarts(root, events) ?? [root];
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
    private static IEnumerable<(Node Child, bool Descends)> RecurrenceChildren(Node node)
    {
        if (PrototypeCompositeShape.StartChildren(node) is { } standalone)
            return standalone.Select(child => (child, true));
        if (node.Type == typeof(HostedComposite))
            return node.CompositeDirectStarts.Select(child => (child, false))
                .Concat(node.CompositeStartChildren.Concat(node.CompositeScheduledStartPaths).Select(child => (child, true)));
        if (PrototypeCompositeShape.GraphEntries(node) is not { } graph) return [];
        var entries = graph.ScheduledEntries(node).Select(child => (child, false));
        return graph.ScheduledStartPath(node) is { } first ? entries.Append((first, true)) : entries;
    }
}
