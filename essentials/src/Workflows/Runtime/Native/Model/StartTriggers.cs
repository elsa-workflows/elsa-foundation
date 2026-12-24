using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kernel.Native;

/// <summary>
/// Which trigger activities start a run: the old core's <c>CanStartWorkflow</c> on trigger activities. A trigger whose
/// <see cref="Input"/> is a literal false only waits, also where a run begins: it is a wait route, never a start route, and
/// a start delivered to it is not taken. Unbound (a workflow built in code), it may start a run. Bind it to a literal
/// boolean: the route table and the event starts are fixed when a definition is registered, so a computed value is read
/// there as no value, and the trigger may start a run.
/// </summary>
public static class NativeStartTriggers
{
    public const string Input = "CanStartWorkflow";

    /// <summary>Whether <paramref name="node"/> may start a run where one begins: false only for a literal false.</summary>
    public static bool CanStart(Node node) =>
        !(node.Inputs.GetValueOrDefault(Input) is LiteralBinding { Value: JsonValue value } && value.GetValueKind() == JsonValueKind.False);

    /// <summary>The Events a run of <paramref name="workflow"/> can begin at, by their event: where a run begins, and allowed to start one.</summary>
    public static IEnumerable<Node> StartEvents(Workflow workflow) =>
        StartsOf(workflow.Root, events: true).Where(node => (IsPrototypePublishStart(node) || node.Hosted?.PublishStart == true) && CanStart(node));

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

    internal static bool DeliversLegacyEmptyStart(Workflow workflow, string selected) =>
        StartEvents(workflow).Any(node => IsPrototypePublishStart(node) && node.Id == selected);

    private static bool IsPrototypePublishStart(Node node) => typeof(IPrototypePublishStart).IsAssignableFrom(node.Type);
}
