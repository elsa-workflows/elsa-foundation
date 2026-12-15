using System.Globalization;
using System.Text.Json;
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
/// <param name="LowercaseKeysOf">A member whose keys are canonicalized to lower case, such as a request's headers: a read
/// selecting one of its keys selects it in lower case.</param>
internal sealed record ResultProjection(string? Path, IReadOnlyDictionary<string, string>? Members = null, string? Refused = null,
    bool LowercaseFirstMember = false, string? LowercaseKeysOf = null);

/// <summary>
/// What the mapper knows about each release 1 activity: how its compiled inputs, keyed as the old core's activity declares
/// them, become Native inputs, the Native inputs an absent one implies, and where its result projections are. An input
/// whose key names a Native input (ignoring case) passes through unless a rule says otherwise; an input with neither is
/// refused, so a behaviour this host does not model is never dropped without a word.
/// </summary>
/// <remarks>
/// Limits, each refused with the node and input named:
/// <list type="bullet">
/// <item>Delay takes a literal duration only, in the form publishing writes a time span (<c>00:00:05</c>,
/// <c>1.00:00:00</c>). Publishing reads an authored bare number such as <c>5</c> as days, as System.Text.Json does, and
/// writes <c>5.00:00:00</c>, so both cores wait five days. A value in any other form is refused.</item>
/// <item>Event takes a literal <c>CanStartWorkflow</c> flag to distinguish a start from a wait.</item>
/// <item>A loop body reads its own loop's item or index, or an outer loop's when no loop between declares the same name;
/// an outer loop's item behind an inner ForEach is refused.</item>
/// <item>A Publish Event with a correlation id resumes only the Event waits that hold it, as on the old core, but starts
/// no run: Event starts listen on the event name alone (spec 1259).</item>
/// </list>
/// </remarks>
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

        NativeActivityShape Designer(Type type)
        {
            var shape = Add(type);
            shape.AbsentDefaults.Add(new("DesignerResult", _ => true, JsonValue.Create(true)));
            shape.Results["$result"] = new("");
            return shape;
        }

        var userTask = Add(typeof(Native.CreateUserTask));
        userTask.Results["$result"] = new("");
        userTask.Results["TaskId"] = new("taskId");
        userTask.Results["Action"] = new("action");
        userTask.Results["Data"] = new("data");

        var @event = Add(typeof(Native.Event));
        // Start new workflows is fixed at publish on the old core: a literal boolean. Event's old default, true, is Native's.
        @event.Rules[Native.NativeStartTriggers.Input] = StartsWorkflows(true);
        // CorrelationId and ExpiresAt pass by name: Native's Event narrows its wait and checks the deadline (spec 1259).
        @event.Results["Result"] = new("EventName");
        @event.Results["Payload"] = new("Payload");

        // CorrelationId and IsLocalEvent pass by name (spec 1259).
        Add(typeof(Native.PublishEvent));

        Add(typeof(Native.Delay)).Rules["Duration"] = new InputRule.Literal("Milliseconds", Milliseconds, "a literal time span such as 00:00:05",
            "Use a literal duration.");

        Designer(typeof(Native.Timer)).Results["Result"] = new("interval");
        Designer(typeof(Native.Cron)).Results["Result"] = new("expression");

        var dispatch = Add(typeof(Native.DispatchWorkflow));
        // The definition id as given: the host resolves it to the artifact it serves when the child starts
        // (NativeExecutionOptions.ServedWorkflow).
        dispatch.Rules["WorkflowDefinitionId"] = new InputRule.Pass("Workflow");
        dispatch.Rules["Inputs"] = new InputRule.Pass("Input");
        // Spec 1245 FR-028: the input is gone. A workflow published before that may still carry it. Literal true is
        // what this host does anyway, so it runs, and so does literal false on a dispatch that does not wait (the
        // mapper sees that). Anything else is refused with what the author can do, because the designer no longer
        // shows the input to clear it there.
        dispatch.Rules["CancelChildOnParentCancellation"] = new InputRule.Unmodelled(IsTrue,
            "Dispatch Workflow no longer has Cancel child on parent cancellation, and a child that a workflow waits for is always cancelled with it",
            "Import the Elsa 3 workflow again, or remove CancelChildOnParentCancellation from this activity in the workflow's JSON and publish it again.");
        // The correlation id passes by name: Native's Dispatch reads it as the designer's activity does.
        // The designer's outputs (spec 1245 FR-004), which Native's result names alike.
        dispatch.Results["Output"] = new(nameof(Native.DispatchResult.Output));
        dispatch.Results["Status"] = new(nameof(Native.DispatchResult.Status));
        dispatch.Results["ChildWorkflowExecutionId"] = new(nameof(Native.DispatchResult.ChildWorkflowExecutionId));

        // The endpoint's result keeps the Native request's members, so RouteData and ParsedContent keep their paths, and adds
        // the designer's request as Request. Its whole result is not the designer's and stays unmapped.
        // A GraphActivity's inputs and results are its boundary's own (NativeExecutableMapper.MapGraph).
        Add(typeof(Native.GraphActivity)).Results["$result"] = new("");
        return shapes;
    }

    // A literal boolean; a literal null is the old default.
    private static InputRule StartsWorkflows(bool fallback) => new InputRule.Literal(Native.NativeStartTriggers.Input,
        value => value switch
        {
            null => JsonValue.Create(fallback),
            JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => JsonValue.Create(v.GetValueKind() == JsonValueKind.True),
            _ => null,
        }, "a literal on or off", "Set Start new workflows on or off.");

    private static bool IsNull(JsonNode? value) => value is null;
    private static bool IsTrue(JsonNode? value) => value is JsonValue v && v.GetValueKind() == JsonValueKind.True;
    private static bool IsFalse(JsonNode? value) => value is JsonValue v && v.GetValueKind() == JsonValueKind.False;

    // Publishing writes a time span as System.Text.Json does, [-][d.]hh:mm:ss[.fffffff]; anything else is refused.
    private static JsonNode? Milliseconds(JsonNode? value)
    {
        if (value is not JsonValue v || !v.TryGetValue<string>(out var text) || !text.Contains(':', StringComparison.Ordinal) ||
            !TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out var span) || span < TimeSpan.Zero)
            return null;
        return JsonValue.Create((long)span.TotalMilliseconds);
    }

    // A Connection reference is its name, or the reference object the designer stores ({ "connection": name, "type": ... }).
    internal static JsonNode? ConnectionName(JsonNode? value) => value switch
    {
        JsonValue v when v.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name) => JsonValue.Create(name),
        JsonObject o when o["connection"] is JsonValue v && v.TryGetValue<string>(out var name) &&
            !string.IsNullOrWhiteSpace(name) && IsHttpConnectionType(o["type"]) => JsonValue.Create(name),
        _ => null,
    };

    private static bool IsHttpConnectionType(JsonNode? value) => value is null ||
        value is JsonValue v && v.TryGetValue<string>(out var type) && string.Equals(type, "http", StringComparison.OrdinalIgnoreCase);
}
