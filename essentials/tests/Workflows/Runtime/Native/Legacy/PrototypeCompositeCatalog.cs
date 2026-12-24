namespace Kernel.Native;

/// <summary>The activities used by the direct-turn simulator tests.</summary>
public static class PrototypeCompositeCatalog
{
    public static IReadOnlyDictionary<string, Type> Supported { get; } = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        ["Elsa.Sequence"] = typeof(Sequence),
        ["Elsa.If"] = typeof(If),
        ["Elsa.Switch"] = typeof(Switch),
        ["Elsa.For"] = typeof(For),
        ["Elsa.ForEach"] = typeof(ForEach),
        ["Elsa.While"] = typeof(While),
        ["Elsa.Do"] = typeof(Do),
        ["Elsa.Parallel"] = typeof(Parallel),
        ["Elsa.Flowchart"] = typeof(Flowchart),
        ["Elsa.Complete"] = typeof(Complete),
    };

    public static Type? Find(string key) => Supported.GetValueOrDefault(key);

    public static (IReadOnlyDictionary<string, string>? Aliases, IReadOnlyDictionary<string, string>? BoundMarkers)? Inputs(Type activity) =>
        PrototypeCompositeShape.Definition(activity) is { } shape ? (shape.InputAliases, shape.BoundInputMarkers) : null;
}
