using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Activities.Http.Models;
using Elsa.Primitives.Models;

namespace Elsa.Activities.Http.Kernel;

/// <summary>The request payload shared by the module's edge and its registered endpoint.</summary>
internal sealed record HttpWorkflowRequest(string Method, string Path, JsonNode? Body = null)
{
    internal static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web);

    public IReadOnlyDictionary<string, string> Headers { get; init; } = HttpFields.None;
    public IReadOnlyDictionary<string, string> Query { get; init; } = HttpFields.None;
    public IReadOnlyDictionary<string, string> RouteValues { get; init; } = HttpFields.None;
    public string? EndpointPath { get; init; }
    public string? BodyText { get; init; }
    public IReadOnlyList<WorkflowFile>? Files { get; init; }

    /// <summary>
    /// Whether <see cref="Body"/> holds the fields of a form by name, a single value as text and several as a list. Off
    /// the wire when false, so any other request is stored as before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FormBody { get; init; }

    internal HttpEndpointResult Result()
    {
        var route = HttpFields.RouteValues(RouteValues);
        var request = new HttpRequestModel((EndpointPath ?? Path).Trim('/').ToLowerInvariant(), Method.ToUpperInvariant(),
            Fields(HttpFields.RequestHeaders(Headers)), Fields(HttpFields.Query(Query)), BodyText ?? ReadBodyText(Body), route,
            form: FormBody && Body is JsonObject fields ? FormOf(fields) : null, files: null, queryKeys: StringComparer.Ordinal);
        var files = Files ?? [];
        return new(request, route, Body is null ? null : JsonSerializer.SerializeToElement(Body), files,
            files is [var first, ..] ? first : null);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Fields(IReadOnlyDictionary<string, string> fields) =>
        fields.ToDictionary(field => field.Key, field => (IReadOnlyList<string>)new[] { field.Value }, StringComparer.Ordinal);

    /// <summary>The form's fields as a body: a single value as text and several as a list, as Elsa 3 read them (spec 1247 D5).</summary>
    internal static JsonObject FormBodyOf(IEnumerable<KeyValuePair<string, IReadOnlyList<string>>> form) =>
        new(form.Select(field => KeyValuePair.Create(field.Key, field.Value is [var single]
            ? JsonValue.Create(single)
            : (JsonNode?)new JsonArray([.. field.Value.Select(value => (JsonNode?)JsonValue.Create(value))]))));

    // The designer's request form: every field a list of its values.
    private static Dictionary<string, IReadOnlyList<string>> FormOf(JsonObject fields) =>
        fields.ToDictionary(field => field.Key, field => (IReadOnlyList<string>)(field.Value is JsonArray values
            ? [.. values.Select(value => value!.GetValue<string>())]
            : [field.Value!.GetValue<string>()]), StringComparer.Ordinal);

    private static string? ReadBodyText(JsonNode? body) => body switch
    {
        null => null,
        JsonValue text when text.TryGetValue<string>(out var value) => value,
        _ => body.ToJsonString()
    };
}
