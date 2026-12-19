using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.TestSupport;

public static class PrototypeHttpMapping
{
    public const string WaitUnavailable =
        "An HTTP Endpoint that waits for a request doesn't run on this host yet: only one that starts the workflow does. " +
        "Turn on its start-a-workflow option and put it where the workflow begins, or wait for an event instead.";

    private static readonly IReadOnlyDictionary<string, Type> Activities = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        ["Elsa.HttpEndpoint"] = typeof(Native.HttpEndpoint),
        ["Elsa.WriteHttpResponse"] = typeof(Native.WriteHttpResponse)
    };

    private static readonly IReadOnlyDictionary<Type, PrototypeActivityShape> Shapes = Build();

    private static IReadOnlyDictionary<Type, PrototypeActivityShape> Build()
    {
        const string DesignerResult = "DesignerResult";
        var shapes = new Dictionary<Type, PrototypeActivityShape>();
        PrototypeActivityShape Add(Type type)
        {
            var shape = new PrototypeActivityShape(type);
            shapes.Add(type, shape);
            return shape;
        }

        // Spec 1257: each of these completes with the designer's result when DesignerResult is on, which every published node
        // asks for, so a read selects inside the designer's shape by the designer's names.
        PrototypeActivityShape Designer(Type type)
        {
            var shape = Add(type);
            shape.AbsentDefaults.Add(new(DesignerResult, _ => true, JsonValue.Create(true)));
            shape.Results["$result"] = new("");
            return shape;
        }

        var respond = Designer(typeof(Native.WriteHttpResponse));
        respond.Results["StatusCode"] = new("statusCode");
        respond.Results["Headers"] = new("headers");
        respond.Results["Body"] = new("body");
        respond.Results["ContentType"] = new("contentType");

        var endpoint = Add(typeof(Native.HttpEndpoint));
        endpoint.AbsentDefaults.Add(new(DesignerResult, _ => true, JsonValue.Create(true)));
        // The HttpEndpoint's default for Start new workflows is false: it only waits. Native's default is true, so false is
        // bound when the node leaves it out, as a node published before the designer declared that default does.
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
        // Header names and route parameters use lower-case keys in the request result.
        endpoint.Results["Request"] = new("Request", LowercaseKeysOf: ["headers", "routeData"]);
        endpoint.Results["RouteData"] = new("RouteValues", LowercaseFirstMember: true);
        endpoint.Results["ParsedContent"] = new("Body");
        // The uploaded files in the designer's shape (spec 1247 D5): Files is empty without uploads, File the first or null.
        endpoint.Results["Files"] = new(nameof(Native.HttpRequest.Files));
        endpoint.Results["File"] = new(nameof(Native.HttpRequest.File));

        endpoint.PrototypeRefusal = (capabilities, workflow, node) =>
        {
            if (Native.PrototypeHttp.StartEndpoints(workflow).Contains(node)) return null;
            if (!capabilities.RequestWaits) return WaitUnavailable;
            if (node.Inputs.GetValueOrDefault("Path") is not Native.LiteralBinding { Value: not null })
                return "An HTTP Endpoint that waits needs a route template the host can publish. Set a literal Path and bind its parameters through Route values.";
            if (node.Inputs.GetValueOrDefault("Method") is { } method && method is not Native.LiteralBinding { Value: not null })
                return "An HTTP Endpoint that waits needs an HTTP method the host can publish. Select one literal method.";
            return null;
        };
        return shapes;
    }

    internal static PrototypeActivityShape? FindShape(Type type) => Shapes.GetValueOrDefault(type);

    public static IReadOnlyDictionary<string, Type> Supported => Activities;

    public static Type? Find(string key) => Activities.GetValueOrDefault(key);

    private static InputRule StartsWorkflows(bool fallback) => new InputRule.Literal(Native.NativeStartTriggers.Input,
        value => value switch
        {
            null => JsonValue.Create(fallback),
            JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => JsonValue.Create(v.GetValueKind() == JsonValueKind.True),
            _ => null
        }, "a literal on or off", "Set Start new workflows on or off.");

    private static bool IsNull(JsonNode? value) => value is null;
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
}
