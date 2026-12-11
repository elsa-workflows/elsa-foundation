using System.Text.Json.Nodes;

namespace Kernel.Native;

/// <summary>
/// The HTTP activities' results as the designer runtime serializes them (spec 1257), for <see cref="HttpEndpoint"/> and
/// <see cref="WriteHttpResponse"/> with their <c>DesignerResult</c> input on. The kernel's HTTP rules still hold: header
/// names are in lower case, credentials are left out, and a repeated field is one joined value. The shapes are the
/// designer's: each field is an array of values.
/// </summary>
internal static class DesignerHttpResults
{
    private const string MultipartFormData = "multipart/form-data";

    /// <summary>
    /// The designer's <c>HttpRequestModel</c> without files, which the endpoint's result holds apart:
    /// <c>{ path, method, headers, query, body, routeData }</c>, and <c>form</c> for multipart form content, whose body the
    /// designer keeps as fields only.
    /// </summary>
    public static JsonObject Request(HttpRequest request)
    {
        var form = IsMultipart(request.Headers) && request.Body is JsonObject fields ? Form(fields) : null;
        var model = new JsonObject
        {
            ["path"] = request.EndpointPath ?? request.Path.Trim('/'),
            ["method"] = request.Method.ToUpperInvariant(),
            ["headers"] = Fields(request.Headers),
            ["query"] = Fields(request.Query),
            ["body"] = form is null ? BodyText(request) : null,
            ["routeData"] = new JsonObject(request.RouteValues.Select(value => KeyValuePair.Create(value.Key, (JsonNode?)value.Value))),
        };
        if (form is not null) model["form"] = form;
        return model;
    }

    /// <summary>
    /// The designer's <c>HttpResponseInstruction</c>: <c>{ statusCode, headers, body, contentType }</c>. Each header is under
    /// the name the author gave it, its value an array; the content type is the one the author set, null when none.
    /// </summary>
    public static JsonObject Response(int statusCode, JsonObject? authored, IReadOnlyDictionary<string, string> headers, JsonNode? body, string? contentType)
    {
        var named = new JsonObject();
        foreach (var (name, _) in authored ?? [])
            if (headers.TryGetValue(name, out var value))
                named[name] = new JsonArray(value);
        return new JsonObject
        {
            ["statusCode"] = statusCode,
            ["headers"] = named,
            ["body"] = body?.DeepClone(),
            ["contentType"] = contentType,
        };
    }

    // The body as the client sent it: the text the edge kept for a parsed JSON body, a text body itself, or, for a
    // request stored before the edge kept the text, the parsed body written as JSON.
    private static string? BodyText(HttpRequest request) => request.BodyText ?? request.Body switch
    {
        null => null,
        JsonValue text when text.TryGetValue<string>(out var value) => value,
        var parsed => parsed.ToJsonString(),
    };

    private static JsonObject Fields(IReadOnlyDictionary<string, string> fields) =>
        new(fields.Select(field => KeyValuePair.Create(field.Key, (JsonNode?)new JsonArray(field.Value))));

    // Multipart fields arrive as one value as a string and several as an array; the designer's form holds arrays.
    private static JsonObject Form(JsonObject fields) =>
        new(fields.Select(field => KeyValuePair.Create(field.Key, (JsonNode?)(field.Value is JsonArray values
            ? new JsonArray([.. values.Select(value => value?.DeepClone())])
            : new JsonArray(field.Value?.DeepClone())))));

    private static bool IsMultipart(IReadOnlyDictionary<string, string> headers) =>
        headers.TryGetValue("content-type", out var type) && type.TrimStart().StartsWith(MultipartFormData, StringComparison.OrdinalIgnoreCase);
}
