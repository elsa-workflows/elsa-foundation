namespace Kernel.Native;

// Standalone Native definitions predate the hosted registration model. These callbacks retain the simulator's authored
// shape without asking the engine's migration, input or trigger code to recognise a particular composite.
internal interface IPrototypeStructureMigration
{
    StructuredMigrationFinding? ValidateStructure(Node before, Node after, IReadOnlyList<string[]> selections, bool scheduledOnly);
}

internal interface IPrototypeStartChildren
{
    IEnumerable<Node> StartChildren(Node node);
}

internal interface IPrototypeGraphEntries
{
    IEnumerable<Node> DirectStarts(Node node, bool events);
    IEnumerable<Node> ScheduledEntries(Node node);
    Node? ScheduledStartPath(Node node);
}

internal interface IPrototypeEntryOnlyInputs;
internal interface IPrototypeBoundaryExit;

internal interface IPrototypeCaptureBehavior
{
    IReadOnlyList<string> PreserveAbsentCaptures { get; }
}

internal interface IPrototypeCompositeDefinition
{
    void Validate(Node node, string workflow)
    {
        if (node.Cases.Count != 0)
            throw new InvalidOperationException($"Node '{node.Id}' in '{workflow}' has cases and is no Switch.");
    }
}

internal static class PrototypeCompositeShape
{
    internal static IPrototypeCompositeDefinition? Definition(Type type) => typeof(IPrototypeCompositeDefinition).IsAssignableFrom(type)
        ? (IPrototypeCompositeDefinition)Activator.CreateInstance(type)!
        : null;

    internal static IEnumerable<Node>? StartChildren(Node node) => typeof(IPrototypeStartChildren).IsAssignableFrom(node.Type)
        ? ((IPrototypeStartChildren)Activator.CreateInstance(node.Type)!).StartChildren(node)
        : null;

    internal static IPrototypeGraphEntries? GraphEntries(Node node) =>
        typeof(IPrototypeGraphEntries).IsAssignableFrom(node.Type)
            ? (IPrototypeGraphEntries)Activator.CreateInstance(node.Type)! : null;

    internal static bool SameChildren(IEnumerable<Node> before, IEnumerable<Node> after) =>
        before.Select(child => (child.Id, child.Slot)).SequenceEqual(after.Select(child => (child.Id, child.Slot)));

    internal static StructuredMigrationFinding? KeepSingleBody(Node before, Node after) =>
        before.Children.Count == 1 && SameChildren(before.Children, after.Children) ? null : StructuredMigrationFinding.ChildLayout;
}
