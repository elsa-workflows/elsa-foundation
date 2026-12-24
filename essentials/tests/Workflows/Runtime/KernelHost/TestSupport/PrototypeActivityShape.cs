using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.TestSupport;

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
    public sealed record Unmodelled(Func<JsonNode?, bool> Accepts, string Reason, string Action,
        Func<ExecutableNode, RuntimeInputBinding, bool>? AcceptsBinding = null) : InputRule;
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

/// <summary>The classic input and result shapes used by the non-packable simulator fixtures.</summary>
internal sealed class PrototypeActivityShape : IPrototypeExecutableShape
{
    private readonly Dictionary<string, string> _nativeInputs;

    internal PrototypeActivityShape(Type type, IReadOnlyDictionary<string, string>? aliases = null,
        IReadOnlyDictionary<string, string>? markers = null)
    {
        ActivityType = type;
        _nativeInputs = type.GetProperties()
            .Where(property => property.IsDefined(typeof(Native.InputAttribute), inherit: true))
            .ToDictionary(property => property.Name, property => property.Name, StringComparer.OrdinalIgnoreCase);
        if (aliases is not null)
            foreach (var (source, target) in aliases) Rules.Add(source, new InputRule.Pass(target));
        if (markers is not null)
            foreach (var (source, marker) in markers)
            {
                BoundMarkers.Add(source, marker);
                Rules.Add(marker, new InputRule.Unmodelled(value => value is null, "it is set by the host", "Clear the input."));
            }
    }

    public Type ActivityType { get; }

    public Dictionary<string, InputRule> Rules { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<AbsentDefault> AbsentDefaults { get; } = [];

    /// <summary>
    /// A compiled input whose being bound the Native activity must know, as its value may itself be null: when the node binds
    /// it, the Native input named here is bound to true.
    /// </summary>
    public Dictionary<string, string> BoundMarkers { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal Func<ExecutableNode, IEnumerable<WorkflowExecutableDependency>, bool, Native.TestRunChildSelection?>? BindTestChild { get; set; }

    public Dictionary<string, ResultProjection> Results { get; } = new(StringComparer.Ordinal);

    internal Func<KernelHostCapabilities, Native.Workflow, Native.Node, string?>? PrototypeRefusal { get; set; }

    /// <summary>The rule for a compiled input, or null when the Native activity has no such input.</summary>
    private InputRule? RuleFor(string input) =>
        Rules.TryGetValue(input, out var rule) ? rule : _nativeInputs.TryGetValue(input, out var native) ? new InputRule.Pass(native) : null;

    public Native.TestRunChildSelection? SelectTestChild(ExecutableNode source,
        IEnumerable<WorkflowExecutableDependency> children, bool required) => BindTestChild?.Invoke(source, children, required);

    public string? Refuse(KernelHostCapabilities capabilities, Native.Workflow workflow, Native.Node node) =>
        PrototypeRefusal?.Invoke(capabilities, workflow, node);

    public void MapInputs(ExecutableNode source, Native.Node node, IReadOnlySet<string> consumed,
        Func<RuntimeInputBinding, string, Native.Binding?> mapBinding)
    {
        var id = source.ExecutableNodeId;
        var bindings = source.InputBindings.OrderBy(pair => pair.Key, StringComparer.Ordinal);
        foreach (var (key, binding) in bindings)
        {
            if (consumed.Contains(key)) continue;
            var mapped = mapBinding(binding, key);
            switch (RuleFor(key))
            {
                case InputRule.Pass pass:
                    if (mapped is null) break;
                    node.Inputs[pass.Native] = mapped;
                    // As the old core reads it, an explicit null literal binds nothing.
                    if (BoundMarkers.TryGetValue(key, out var marker) && mapped is not Native.LiteralBinding { Value: null })
                        node.Inputs[marker] = new Native.LiteralBinding(JsonValue.Create(true));
                    break;
                case InputRule.Literal literal:
                    if (mapped is null || literal.NullIsUnset && mapped is Native.LiteralBinding { Value: null }) break;
                    if (mapped is not Native.LiteralBinding value || literal.Convert(value.Value) is not { } converted)
                        throw NativeMappingRefusedException.Binding(id, key, $"On this host this input takes {literal.Expected}. {literal.Action}");
                    node.Inputs[literal.Native] = new Native.LiteralBinding(converted);
                    break;
                case InputRule.Unmodelled unmodelled:
                    if (mapped is null || unmodelled.AcceptsBinding?.Invoke(source, binding) == true) break;
                    if (mapped is not Native.LiteralBinding fixedValue || !unmodelled.Accepts(fixedValue.Value))
                        throw NativeMappingRefusedException.Binding(id, key, $"This value does not run on this host: {unmodelled.Reason}. {unmodelled.Action}");
                    break;
                default:
                    // An input the design activity declares and the document leaves unset reaches here as an absent
                    // binding. It carries no value, so there is nothing for this host to refuse.
                    if (mapped is null) break;
                    throw NativeMappingRefusedException.Binding(id, key, $"{node.Type.Name} has no such input on this host. Clear the input.");
            }
        }
        foreach (var fallback in AbsentDefaults)
            if (fallback.Applies(key => source.InputBindings.ContainsKey(key)) && !node.Inputs.ContainsKey(fallback.Native))
                node.Inputs[fallback.Native] = new Native.LiteralBinding(fallback.Value.DeepClone());
    }

    public (string Path, IReadOnlyList<string>? Picked)? MapResult(
        string producer, string projection, IReadOnlyList<string>? segments, string node, string input)
    {
        if (Results.TryGetValue(projection, out var mapped))
        {
            if (mapped.Refused is { } refused)
                throw NativeMappingRefusedException.Binding(node, input, $"This reads {projection} of '{producer}'. {refused}");
            if (segments is not { Count: > 0 })
            {
                if (mapped.Path is null)
                    throw NativeMappingRefusedException.Binding(node, input,
                        $"On this host the whole {projection} of {ActivityType.Name} '{producer}' reads differently. {(mapped.Members is { Count: > 0 } allowed ? $"Read a member of it: {string.Join(", ", allowed.Keys)}." : "Remove this read until the shapes match.")}");
                return (mapped.Path, null);
            }
            if (mapped.Members is { } members)
            {
                if (!members.TryGetValue(segments[0], out var first))
                    throw NativeMappingRefusedException.Binding(node, input,
                        $"On this host the member '{segments[0]}' of {ActivityType.Name} '{producer}''s {projection} reads differently. {(members.Count > 0 ? $"Read one of: {string.Join(", ", members.Keys)}." : "Remove this read until the shapes match.")}");
                segments = [first, .. segments.Skip(1)];
            }
            if (mapped.LowercaseFirstMember)
                segments = [segments[0].ToLowerInvariant(), .. segments.Skip(1)];
            if (mapped.LowercaseKeysOf is { } keyed && segments.Count > 1 && keyed.Contains(segments[0], StringComparer.Ordinal))
                segments = [segments[0], segments[1].ToLowerInvariant(), .. segments.Skip(2)];
            return (mapped.Path ?? "", segments);
        }
        return null;
    }
}
