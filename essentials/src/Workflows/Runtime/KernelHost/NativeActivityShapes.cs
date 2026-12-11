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
internal sealed record ResultProjection(string? Path, IReadOnlyDictionary<string, string>? Members = null, string? Refused = null,
    bool LowercaseFirstMember = false);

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
/// <item>HttpEndpoint takes one HTTP method; Native's endpoint listens on one.</item>
/// <item>HttpEndpoint and Event take <c>CanStartWorkflow</c> as a literal, as the old core fixes it at publish: false makes them
/// waits, even where a run begins. Unbound, an HttpEndpoint only waits and an Event may start a run, as on the old core.</item>
/// <item>A loop body reads its own loop's item or index, or an outer loop's when no loop between declares the same name;
/// an outer loop's item behind an inner ForEach is refused.</item>
/// <item>SendHttpRequest sends no content for an empty Content, as the old core does.</item>
/// <item>SendHttpRequest sends its Content as text, text/plain unless its ContentType says otherwise, as the old core does.</item>
/// <item>HttpEndpoint takes its request timeout, request size limit, response mode and upload limits as literals; the route
/// table refuses Async on an endpoint that waits in the middle of a workflow (spec 1258).</item>
/// <item>Result reads whose shapes differ on this host are refused until the shapes match: an HttpEndpoint request's
/// path, headers, query and body. An HttpEndpoint's ParsedContent reads the same for a JSON
/// or text body; for a body with no content type the old core reads null and Native the body.</item>
/// </list>
/// </remarks>
internal sealed class NativeActivityShape
{
    private static readonly Dictionary<Type, NativeActivityShape> Shapes = Build();

    private readonly Dictionary<string, string> _nativeInputs;

    private NativeActivityShape(Type type)
    {
        _nativeInputs = type.GetProperties()
            .Where(property => property.IsDefined(typeof(Native.InputAttribute), inherit: true))
            .ToDictionary(property => property.Name, property => property.Name, StringComparer.OrdinalIgnoreCase);
    }

    public Dictionary<string, InputRule> Rules { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<AbsentDefault> AbsentDefaults { get; } = [];

    /// <summary>
    /// A compiled input whose being bound the Native activity must know, as its value may itself be null: when the node binds
    /// it, the Native input named here is bound to true.
    /// </summary>
    public Dictionary<string, string> BoundMarkers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, ResultProjection> Results { get; } = new(StringComparer.Ordinal);

    public static NativeActivityShape For(Type type) =>
        Shapes.TryGetValue(type, out var shape) ? shape : throw new InvalidOperationException($"No activity shape for {type.Name}.");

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

        foreach (var type in new[]
                 {
                     typeof(Native.Sequence), typeof(Native.If), typeof(Native.Switch), typeof(Native.For), typeof(Native.While),
                     typeof(Native.Do), typeof(Native.Parallel), typeof(Native.Break), typeof(Native.Flowchart),
                     typeof(Native.WriteLine), typeof(Native.WriteLines), typeof(Native.Fault), typeof(Native.WriteHttpResponse),
                 })
            Add(type);

        // Spec 1248: a computed outcome that evaluates to null completes with done, so Complete must know it is bound.
        var complete = Add(typeof(Native.Complete));
        complete.BoundMarkers["ComputedOutcome"] = nameof(Native.Complete.Computed);
        complete.Rules[nameof(Native.Complete.Computed)] = new InputRule.Unmodelled(value => value is null, "it is set by the host", "Clear the input.");

        var forEach = Add(typeof(Native.ForEach));
        forEach.Rules["Collection"] = new InputRule.Pass("Items");
        // Native always declares currentIndex beside currentItem; a body that does not read it is unaffected.
        forEach.Rules["ExposeIndex"] = new InputRule.Unmodelled(_ => true, "", "");

        Add(typeof(Native.Inline)).Results["$result"] = new("");
        Add(typeof(Native.RunJavaScript)).Results["result"] = new("Value");
        Add(typeof(Native.EvaluateDecision)).Results["$result"] = new("");

        var userTask = Add(typeof(Native.CreateUserTask));
        userTask.Results["$result"] = new("");
        userTask.Results["TaskId"] = new("taskId");
        userTask.Results["Action"] = new("action");
        userTask.Results["Data"] = new("data");

        var @event = Add(typeof(Native.Event));
        // Start new workflows is fixed at publish on the old core: a literal boolean. Event's old default, true, is Native's.
        @event.Rules[Native.NativeStartTriggers.Input] = StartsWorkflows(true);
        @event.Rules["CorrelationId"] = new InputRule.Unmodelled(IsNull, "this host matches events by name only", "Clear the correlation id.");
        @event.Rules["ExpiresAt"] = new InputRule.Unmodelled(IsNull, "this host has no match deadline for an event wait", "Clear the match deadline.");
        @event.Results["Result"] = new("EventName");
        @event.Results["Payload"] = new("Payload");

        var publish = Add(typeof(Native.PublishEvent));
        publish.Rules["CorrelationId"] = new InputRule.Unmodelled(IsNull, "this host publishes events by name only", "Clear the correlation id.");
        publish.Rules["IsLocalEvent"] = new InputRule.Unmodelled(value => IsNull(value) || IsFalse(value), "this host has no local events", "Turn off Local event.");

        Add(typeof(Native.Delay)).Rules["Duration"] = new InputRule.Literal("Milliseconds", Milliseconds, "a literal time span such as 00:00:05",
            "Use a literal duration.");

        Add(typeof(Native.Timer)).Results["Result"] = new("Interval");
        Add(typeof(Native.Cron)).Results["Result"] = new("Expression");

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

        var endpoint = Add(typeof(Native.HttpEndpoint));
        // The old HttpEndpoint declares no default for Start new workflows, so unbound it is false: it only waits. Native's
        // default is true, so the old one is bound when the node leaves it out.
        endpoint.Rules[Native.NativeStartTriggers.Input] = StartsWorkflows(false);
        endpoint.AbsentDefaults.Add(new(Native.NativeStartTriggers.Input, bound => !bound(Native.NativeStartTriggers.Input), JsonValue.Create(false)));
        endpoint.Rules["SupportedMethods"] = new InputRule.Literal("Method", OneMethod, "one HTTP method", "Select a single method.");
        endpoint.AbsentDefaults.Add(new("Method", bound => !bound("SupportedMethods"), JsonValue.Create("GET")));
        endpoint.Rules["Authorize"] = new InputRule.Unmodelled(value => IsNull(value) || IsFalse(value), "this host's HTTP edge does not authorize routes", "Turn off Authorize.");
        endpoint.Rules["Policy"] = new InputRule.Unmodelled(IsNull, "this host's HTTP edge does not authorize routes", "Clear the policy.");
        // Spec 1258: the route's request settings, fixed at publish. The route table reads them and the HTTP edge applies them.
        endpoint.Rules["RequestTimeout"] = new InputRule.Literal(nameof(Native.HttpEndpoint.RequestTimeout), TimeoutMilliseconds,
            "a literal time span such as 00:00:30", "Use a literal request timeout, or clear it.", NullIsUnset: true);
        endpoint.Rules["RequestSizeLimit"] = new InputRule.Literal(nameof(Native.HttpEndpoint.RequestSizeLimit), WholeNumber,
            "a literal number of bytes, 0 or more", "Use a literal request size limit, or clear it.", NullIsUnset: true);
        endpoint.Rules["ResponseMode"] = new InputRule.Literal(nameof(Native.HttpEndpoint.RespondAsync), RespondsAsync,
            "a literal response mode, Sync or Async", "Select the response mode directly.", NullIsUnset: true);
        // Spec 1247's upload checks, which the HTTP edge applies before it starts or resumes anything.
        endpoint.Rules["FileSizeLimit"] = new InputRule.Literal(nameof(Native.HttpEndpoint.FileSizeLimit), WholeNumber,
            "a literal number of bytes, 0 or more", "Use a literal file size limit, or clear it.", NullIsUnset: true);
        foreach (var list in new[] { nameof(Native.HttpEndpoint.AllowedFileExtensions), nameof(Native.HttpEndpoint.BlockedFileExtensions), nameof(Native.HttpEndpoint.AllowedMimeTypes) })
            endpoint.Rules[list] = new InputRule.Literal(list, Texts, "a literal list of text", "Use a literal list, or clear it.", NullIsUnset: true);
        // A request's method reads alike. Its path, headers, query, and body can differ and are refused.
        endpoint.Results["Request"] = new(null, new Dictionary<string, string>(StringComparer.Ordinal) { ["method"] = "Method" });
        endpoint.Results["RouteData"] = new("RouteValues", LowercaseFirstMember: true);
        endpoint.Results["ParsedContent"] = new("Body");
        // The uploaded files in the designer's shape (spec 1247 D5): Files is empty without uploads, File the first or null.
        endpoint.Results["Files"] = new(nameof(Native.HttpRequest.Files));
        endpoint.Results["File"] = new(nameof(Native.HttpRequest.File));

        var send = Add(typeof(Native.SendHttpRequest));
        send.Rules["Content"] = new InputRule.Pass("Body");
        send.Rules["RequestHeaders"] = new InputRule.Pass("Headers");
        send.Rules["Connection"] = new InputRule.Literal("Connection", ConnectionName, "a literal Connection reference", "Select the Connection directly.");
        send.AbsentDefaults.Add(new("Method", bound => !bound("Method"), JsonValue.Create("GET")));
        // The old Content is text, sent as it is with its ContentType, text/plain by default.
        send.AbsentDefaults.Add(new("ContentType", bound => bound("Content") && !bound("ContentType"), JsonValue.Create("text/plain")));
        send.Results["StatusCode"] = new("StatusCode");
        // Every published node asks for the designer's result (spec 1250): the body as text, and each header's values as
        // an array under the name the server sent.
        send.AbsentDefaults.Add(new(nameof(Native.SendHttpRequest.DesignerResult), _ => true, JsonValue.Create(true)));
        send.Results["ResponseBody"] = new(nameof(Native.HttpResponseResult.Body));
        send.Results["ResponseHeaders"] = new(nameof(Native.HttpResponseResult.Headers));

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

    // ResponseMode serializes as its name or its number: Async is 0, Sync is 1.
    private static JsonNode? RespondsAsync(JsonNode? value) => value is not JsonValue v ? null
        : v.TryGetValue<string>(out var name) ? name.Trim() switch
        {
            var sync when string.Equals(sync, "Sync", StringComparison.OrdinalIgnoreCase) => JsonValue.Create(false),
            var async when string.Equals(async, "Async", StringComparison.OrdinalIgnoreCase) => JsonValue.Create(true),
            _ => null,
        }
        : v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<int>(out var number) && number is 0 or 1 ? JsonValue.Create(number == 0)
        : null;

    // A request timeout in whole milliseconds, rounded up so that any time span above zero stays a deadline.
    private static JsonNode? TimeoutMilliseconds(JsonNode? value) =>
        Milliseconds(value) is not null && value is JsonValue v && v.TryGetValue<string>(out var text) &&
        TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out var span)
            ? JsonValue.Create((long)Math.Ceiling(span.TotalMilliseconds))
            : null;

    // A whole number, 0 or more: publishing writes a long as a JSON number.
    private static JsonNode? WholeNumber(JsonNode? value) =>
        value is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<long>(out var number) && number >= 0 ? JsonValue.Create(number) : null;

    // A list of text, its blank entries dropped and the rest trimmed, as the designer's upload limits clean it.
    private static JsonNode? Texts(JsonNode? value)
    {
        if (value is not JsonArray items) return null;
        var texts = new JsonArray();
        foreach (var item in items)
        {
            if (item is not JsonValue text || text.GetValueKind() != JsonValueKind.String || text.GetValue<string>() is not { } entry) return null;
            if (!string.IsNullOrWhiteSpace(entry)) texts.Add(entry.Trim());
        }
        return texts;
    }

    // Publishing writes a time span as System.Text.Json does, [-][d.]hh:mm:ss[.fffffff]; anything else is refused.
    private static JsonNode? Milliseconds(JsonNode? value)
    {
        if (value is not JsonValue v || !v.TryGetValue<string>(out var text) || !text.Contains(':', StringComparison.Ordinal) ||
            !TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out var span) || span < TimeSpan.Zero)
            return null;
        return JsonValue.Create((long)span.TotalMilliseconds);
    }

    private static JsonNode? OneMethod(JsonNode? value) =>
        value is JsonArray { Count: 1 } methods && methods[0] is JsonValue method && method.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name)
            ? JsonValue.Create(name.Trim().ToUpperInvariant())
            : null;

    // A Connection reference is its name, or the reference object the designer stores ({ "connection": name, "type": ... }).
    private static JsonNode? ConnectionName(JsonNode? value) => value switch
    {
        JsonValue v when v.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name) => JsonValue.Create(name),
        JsonObject o when o["connection"] is JsonValue v && v.TryGetValue<string>(out var name) &&
            !string.IsNullOrWhiteSpace(name) && IsHttpConnectionType(o["type"]) => JsonValue.Create(name),
        _ => null,
    };

    private static bool IsHttpConnectionType(JsonNode? value) => value is null ||
        value is JsonValue v && v.TryGetValue<string>(out var type) && string.Equals(type, "http", StringComparison.OrdinalIgnoreCase);
}
