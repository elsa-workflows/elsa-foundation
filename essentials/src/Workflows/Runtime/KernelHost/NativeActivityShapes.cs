using System.Text.Json.Nodes;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>How one compiled input of an activity becomes a Native input.</summary>
internal abstract record InputRule
{
    /// <summary>Bound to the Native input of this name, whatever the binding's source.</summary>
    public sealed record Pass(string Native) : InputRule;

    /// <summary>
    /// Bound to the Native input of this name from a literal only, whose value is converted to the Native shape: the old
    /// core and Native type it differently. Convert returns null when the value has no Native form; the refusal then says
    /// what the input takes and ends with <paramref name="Action"/>. With <paramref name="NullIsUnset"/>, a literal null binds
    /// nothing, as an absent input does.
    /// </summary>
    public sealed record Literal(string Native, Func<JsonNode?, JsonNode?> Convert, string Expected, string Action, bool NullIsUnset = false) : InputRule;

    /// <summary>
    /// An input the Native activity does not model. The binding is accepted, and dropped, when it is absent or a literal that
    /// Native behaves as: <see cref="Accepts"/> says so; anything else is refused with the reason and the action.
    /// </summary>
    public sealed record Unmodelled(Func<JsonNode?, bool> Accepts, string Reason, string Action) : InputRule;
}

/// <summary>A Native input bound to a literal when the compiled node leaves it out, because the old core's default differs.</summary>
/// <param name="Applies">Given which compiled inputs the node binds, whether the default applies.</param>
internal sealed record AbsentDefault(string Native, Func<Func<string, bool>, bool> Applies, JsonNode Value);

/// <summary>Where a compiled result projection is in a Native result, or why a read of it is refused.</summary>
/// <param name="Path">The Native path, "" for the whole result; null when only <paramref name="Members"/> may be read.</param>
/// <param name="Members">The members a read may select, by their old names, to their Native names; null when any member may be read as it is named.</param>
/// <param name="Refused">For a projection whose shape differs on this host: why, and what to read instead.</param>
/// <param name="LowercaseFirstMember">Whether the first selected member is a name canonicalized to lower case.</param>
/// <param name="LowercaseKeysOf">The members whose keys are canonicalized to lower case, such as a request's headers: a read
/// selecting one of their keys selects it in lower case.</param>
internal sealed record ResultProjection(string? Path, IReadOnlyDictionary<string, string>? Members = null, string? Refused = null,
    bool LowercaseFirstMember = false, IReadOnlyList<string>? LowercaseKeysOf = null);

/// <summary>Describes the engine graph boundary's results and the shapes registered by simulator fixtures.</summary>
internal sealed class NativeActivityShape
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, NativeActivityShape> Shapes = new(Build());

    private readonly Dictionary<string, string> _nativeInputs;

    internal NativeActivityShape(Type type)
    {
        _nativeInputs = type.GetProperties()
            .Where(property => property.IsDefined(typeof(Native.InputAttribute), inherit: true))
            .ToDictionary(property => property.Name, property => property.Name, StringComparer.OrdinalIgnoreCase);
        var prototype = Native.PrototypeCompositeShape.Definition(type);
        if (prototype?.InputAliases is { } aliases)
            foreach (var (source, target) in aliases) Rules.Add(source, new InputRule.Pass(target));
        if (prototype?.BoundInputMarkers is { } markers)
            foreach (var (source, marker) in markers)
            {
                BoundMarkers.Add(source, marker);
                Rules.Add(marker, new InputRule.Unmodelled(value => value is null, "it is set by the host", "Clear the input."));
            }
    }

    public Dictionary<string, InputRule> Rules { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<AbsentDefault> AbsentDefaults { get; } = [];

    /// <summary>
    /// A compiled input whose being bound the Native activity must know, as its value may itself be null: when the node binds
    /// it, the Native input named here is bound to true.
    /// </summary>
    public Dictionary<string, string> BoundMarkers { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal bool UsesPrototypeTestChild { get; set; }

    public Dictionary<string, ResultProjection> Results { get; } = new(StringComparer.Ordinal);

    internal Func<KernelHostCapabilities, Native.Workflow, Native.Node, string?>? PrototypeRefusal { get; set; }

    internal static void AddPrototype(Type type, NativeActivityShape shape) => Shapes.TryAdd(type, shape);

    internal static string? RefusePrototype(KernelHostCapabilities capabilities, Native.Workflow workflow, Native.Node node) =>
        Shapes.TryGetValue(node.Type, out var shape) ? shape.PrototypeRefusal?.Invoke(capabilities, workflow, node) : null;

    public static NativeActivityShape For(Type type) =>
        Shapes.TryGetValue(type, out var shape) ? shape : typeof(Native.IPrototypeCompositeDefinition).IsAssignableFrom(type)
            ? new NativeActivityShape(type) : throw new InvalidOperationException($"No activity shape for {type.Name}.");

    /// <summary>The rule for a compiled input, or null when the Native activity has no such input.</summary>
    public InputRule? RuleFor(string input) =>
        Rules.TryGetValue(input, out var rule) ? rule : _nativeInputs.TryGetValue(input, out var native) ? new InputRule.Pass(native) : null;

    private static Dictionary<Type, NativeActivityShape> Build()
    {
        var shapes = new Dictionary<Type, NativeActivityShape>();
        NativeActivityShape Add(Type type)
        {
            var shape = new NativeActivityShape(type);
            shapes.Add(type, shape);
            return shape;
        }

        // A GraphActivity's inputs and results are its boundary's own (NativeExecutableMapper.MapGraph).
        Add(typeof(Native.GraphActivity)).Results["$result"] = new("");
        return shapes;
    }
}
