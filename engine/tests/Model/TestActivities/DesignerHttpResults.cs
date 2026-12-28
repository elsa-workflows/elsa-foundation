using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

/// <summary>
/// The HTTP activities' results as the designer runtime serializes them (spec 1257), for <see cref="HttpEndpoint"/> and
/// <see cref="WriteHttpResponse"/> with their <c>DesignerResult</c> input on. The engine's HTTP rules still hold: header
/// names are in lower case, credentials are left out, and a repeated field is one joined value. The shapes are the
/// designer's: each field is an array of values. The edge reads JSON and text bodies only, so the request has no form
/// fields or files to hold.
/// </summary>
internal static class DesignerHttpResults
{
    /// <summary>
    /// The designer's <c>HttpRequestModel</c>: <c>{ path, method, headers, query, body, routeData }</c>. The path is in
    /// lower case, as the designer normalizes it.
    /// </summary>
    public static JsonObject Request(HttpRequest request) => new()
    {
        ["path"] = (request.EndpointPath ?? request.Path).Trim('/').ToLowerInvariant(),
        ["method"] = request.Method.ToUpperInvariant(),
        ["headers"] = Fields(request.Headers),
        ["query"] = Fields(request.Query),
        ["body"] = BodyText(request),
        ["routeData"] = new JsonObject(request.RouteValues.Select(value => KeyValuePair.Create(value.Key, (JsonNode?)value.Value))),
    };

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

    internal static JsonObject OutboundResponse(int? statusCode, JsonNode? body, JsonObject? headers) => new()
    {
        ["statusCode"] = statusCode,
        ["responseBody"] = body?.DeepClone(),
        ["responseHeaders"] = headers?.DeepClone()
    };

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
}
