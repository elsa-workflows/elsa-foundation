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
        var content = Body is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(Body);
        var request = new HttpRequestModel((EndpointPath ?? Path).Trim('/').ToLowerInvariant(), Method.ToUpperInvariant(),
            Fields(HttpFields.RequestHeaders(Headers)), Fields(HttpFields.Query(Query)), BodyText ?? ReadBodyText(Body), route,
            form: FormBody ? FormOf(content) : null, files: null, queryKeys: StringComparer.Ordinal);
        var files = Files ?? [];
        return new(request, route, content, files, files is [var first, ..] ? first : null);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Fields(IReadOnlyDictionary<string, string> fields) =>
        fields.ToDictionary(field => field.Key, field => (IReadOnlyList<string>)new[] { field.Value }, StringComparer.Ordinal);

    // The designer's request form: every field a list of its values, under its name as sent. Read from the written body,
    // which keeps names that differ only by case apart; a stored body that is no form of text fields is an invalid request.
    private static Dictionary<string, IReadOnlyList<string>> FormOf(JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } fields) throw new JsonException("The request is marked as a form and its body holds no fields.");
        var form = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var field in fields.EnumerateObject())
        {
            IReadOnlyList<string> values = field.Value.ValueKind switch
            {
                JsonValueKind.String => [field.Value.GetString()!],
                JsonValueKind.Array when field.Value.EnumerateArray().All(value => value.ValueKind == JsonValueKind.String) =>
                    [.. field.Value.EnumerateArray().Select(value => value.GetString()!)],
                _ => throw new JsonException($"The form field '{field.Name}' is not text.")
            };
            if (!form.TryAdd(field.Name, values)) throw new JsonException($"The form field '{field.Name}' is repeated.");
        }
        return form;
    }

    private static string? ReadBodyText(JsonNode? body) => body switch
    {
        null => null,
        JsonValue text when text.TryGetValue<string>(out var value) => value,
        _ => body.ToJsonString()
    };
}
