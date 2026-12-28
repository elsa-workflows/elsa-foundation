using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Engine.Model;

// ---- HTTP ------------------------------------------------------------------------------------------------------------

/// <summary>An HTTP request as a workflow receives it. Its headers and query string follow the <see cref="HttpFields"/> rules.</summary>
internal sealed record HttpRequest(string Method, string Path, JsonNode? Body = null)
{
    private readonly IReadOnlyDictionary<string, string> _query = HttpFields.None;
    private readonly IReadOnlyDictionary<string, string> _headers = HttpFields.None;

    /// <summary>The query parameters by name, exactly as sent; a repeated parameter's values joined with ",".</summary>
    public IReadOnlyDictionary<string, string> Query { get => _query; init => _query = HttpFields.Query(value); }

    /// <summary>The header fields by lower-case name, credentials left out; a repeated field's values joined with ", ".</summary>
    public IReadOnlyDictionary<string, string> Headers { get => _headers; init => _headers = HttpFields.RequestHeaders(value); }

    /// <summary>The values of the route template's parameters by lower-case name, as the HTTP edge matched and decoded them.</summary>
    public IReadOnlyDictionary<string, string> RouteValues { get => _routeValues; init => _routeValues = HttpFields.RouteValues(value); }
    private readonly IReadOnlyDictionary<string, string> _routeValues = HttpFields.None;

    /// <summary>
    /// The uploaded files in request order, each a file value (spec 1247 D1: <c>name</c>, <c>fileName</c>,
    /// <c>contentType</c>, <c>length</c>, <c>content</c>); null when the request has none, so a request without files is
    /// stored as before. A completed <see cref="HttpEndpoint"/> holds an empty list instead.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<HttpFile>? Files { get; init; }

    /// <summary>The first uploaded file, set by a completed <see cref="HttpEndpoint"/> only; null when there is none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HttpFile? File { get; init; }

    /// <summary>
    /// The path below the HTTP edge's base path, without leading or trailing slashes: the designer's request path
    /// (spec 1257). Null for a request the edge did not stamp; <see cref="Path"/> is then read without its slashes.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EndpointPath { get; init; }

    /// <summary>
    /// For a body the edge parsed as JSON, its text as the client sent it: the designer's request body (spec 1257). A text
    /// body is its <see cref="Body"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BodyText { get; init; }
}

/// <summary>
/// An uploaded file as a workflow reads it: the spec 1247 file value, with its bytes inline as standard Base64. The JSON
/// names are the camelCase names a converted Elsa 3 script reads (<c>file.name</c>).
/// </summary>
internal sealed record HttpFile(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("contentType")] string ContentType,
    [property: JsonPropertyName("length")] long Length,
    [property: JsonPropertyName("content")] string Content);

/// <summary>An HTTP response as a workflow writes it. Its headers follow the <see cref="HttpFields"/> rules.</summary>
internal sealed record HttpResponse(int StatusCode, string ContentType, JsonNode? Body)
{
    private readonly IReadOnlyDictionary<string, string> _headers = HttpFields.None;

    /// <summary>The header fields by lower-case name, one value each, besides the content type and the edge's own (<see cref="HttpFields.Reserved"/>).</summary>
    public IReadOnlyDictionary<string, string> Headers { get => _headers; init => _headers = HttpFields.ResponseHeaders(value); }
}

internal sealed record HttpWaitState(string Method, string Path);

/// <summary>
/// As a start trigger it completes with the request. In the middle of a workflow it waits for a request on its route: its
/// <see cref="Path"/> is a route template, resolved with <see cref="RouteValues"/>, so that only a request for these values
/// resumes it (<c>orders/{id}/cancel</c> with <c>{ id: 42 }</c> waits on <c>orders/42/cancel</c>).
/// </summary>
internal sealed class HttpEndpoint : StatefulActivity<HttpRequest, HttpWaitState, HttpRequest>
{
    [Input] public string Path { get; set; } = "";
    /// <summary>
    /// In the middle of a workflow, the values of its route's parameters: an object of strings, numbers or booleans. Bound,
    /// it makes <see cref="Path"/> a template to resolve; unbound, the path is literal.
    /// </summary>
    [Input] public JsonObject? RouteValues { get => _routeValues; set => (_routeValues, _routeValuesBound) = (value, true); }
    private JsonObject? _routeValues;
    private bool _routeValuesBound;     // the hydrator sets an input only when the node binds it
    [Input] public string Method { get; set; } = "POST";
    /// <summary>The route's opt-out of the release rule: its caller is answered when the turn ends, not after its commit.</summary>
    [Input] public bool RespondBeforeCommit { get; set; }
    /// <summary>Whether a request on its route starts a run where one begins; false, it only waits (<see cref="StartOption"/>).</summary>
    [Input] public bool CanStartWorkflow { get; set; } = true;
    /// <summary>
    /// Whether the result also holds the request in the designer's shape, as <c>Request</c> (spec 1257). The request's own
    /// members stay, so its other reads keep their paths. The mapper sets it for every published node.
    /// </summary>
    [Input] public bool DesignerResult { get; set; }

    // The route's request settings (HttpRouteOptions): the HTTP edge applies them to a request on its route, so they do
    // not change what the activity does.
    /// <summary>The route's reply deadline in milliseconds when it is shorter than the host's route timeout; 0 or unset leaves the host's.</summary>
    [Input] public long? RequestTimeout { get; set; }
    /// <summary>The largest request body the route reads, in bytes, when it is smaller than the host's maximum.</summary>
    [Input] public long? RequestSizeLimit { get; set; }
    /// <summary>Whether a request that starts a run is answered 202 once the start is admitted, without waiting for the workflow.</summary>
    [Input] public bool RespondAsync { get; set; }
    /// <summary>The largest uploaded file the route accepts, in bytes.</summary>
    [Input] public long? FileSizeLimit { get; set; }
    /// <summary>Only uploads with these extensions are accepted; empty accepts all.</summary>
    [Input] public string[]? AllowedFileExtensions { get; set; }
    /// <summary>Uploads with these extensions are refused.</summary>
    [Input] public string[]? BlockedFileExtensions { get; set; }
    /// <summary>Only uploads with these content types are accepted; empty accepts all.</summary>
    [Input] public string[]? AllowedMimeTypes { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(StartContext<HttpRequest> context)
    {
        if (CanStartWorkflow && context.TryGetTrigger(out var request)) return new(Completed(request));
        // Without route values bound the path is a literal route, as before templates: an expression may compute it,
        // braces and all (HttpRoutes refuses a literal template with parameters and no RouteValues bound). Bound values that
        // came out null on a template fault here rather than wait on a key no request reaches.
        if (!_routeValuesBound || RouteValues is null && !IsTemplate(Path))
            return new(Suspend(new HttpWaitState(Method, Path), new KeyTrigger(HttpRoutes.Key(Method, Path), null, false, false)));
        if (RouteValues is null) return new(Fault("http.route.invalid", $"The route '{Path}' has parameters and its route values are null."));
        string path;
        HttpRouteTemplate template;
        try
        {
            var values = RouteValues is null ? null : HttpFields.RouteValues(HttpFields.Scalars(RouteValues, "route value"));
            template = HttpRouteTemplate.Parse(Path);
            path = template.Resolve(values);
        }
        catch (ArgumentException refused) when (refused is HttpRouteTemplateException or HttpFieldsException)
        {
            return new(Fault("http.route.invalid", refused.Message));
        }
        // A template without parameters is a literal route (HttpRoutes.WaitKey keys it so too).
        var resolved = template.Segments.Any(segment => segment.Kind == HttpRouteSegmentKind.Parameter);
        var trigger = new KeyTrigger(resolved ? HttpRoutes.ResolvedKey(Method, path) : HttpRoutes.Key(Method, path), null, false, false);
        return new(Suspend(new HttpWaitState(Method, path), trigger));
    }

    protected override ValueTask<Transition> ResumeAsync(ResumeContext<HttpWaitState, HttpRequest> context) => new(Completed(context.Trigger));

    private Transition Completed(HttpRequest request)
    {
        // The stamped path and body text serve the designer's request only: the Native result reads as before.
        var native = WithFiles(request) with { EndpointPath = null, BodyText = null };
        if (!DesignerResult) return Complete(native);
        var result = (JsonObject)Values.From(native)!;
        result["Request"] = DesignerHttpResults.Request(request);
        return DesignerResults.Complete(result);
    }

    // The result reads as the designer's: Files, empty without uploads, and File, the first upload or null (spec 1247 D5).
    private static HttpRequest WithFiles(HttpRequest request) => request with
    {
        Files = request.Files ?? [],
        File = request.Files is [var first, ..] ? first : null,
    };

    private static bool IsTemplate(string path)
    {
        try { return HttpRouteTemplate.Parse(path).Segments.Any(segment => segment.Kind != HttpRouteSegmentKind.Literal); }
        catch (HttpRouteTemplateException) { return false; }
    }
}

/// <summary>The response is the activity's result and goes out on the live channel. It does not end the workflow.</summary>
internal sealed class WriteHttpResponse : Activity<HttpResponse>
{
    [Input] public int StatusCode { get; set; } = 200;
    /// <summary>The explicit media type, or blank to infer it from the body.</summary>
    [Input] public string? ContentType { get; set; }
    [Input] public JsonNode? Body { get; set; }
    /// <summary>Response headers besides the content type. Each value is a scalar or a single string in an array.</summary>
    [Input] public JsonObject? Headers { get; set; }
    /// <summary>
    /// Whether the result has the designer's shape, <c>{ statusCode, headers, body, contentType }</c>, and a status below 1
    /// sends 200, as on the designer runtime (spec 1257). The mapper sets it for every published node.
    /// </summary>
    [Input] public bool DesignerResult { get; set; }

    protected override ValueTask<Transition> ExecuteAsync(TestContext context)
    {
        IReadOnlyDictionary<string, string> headers;
        try { headers = HttpFields.AuthoredResponseHeaders(Headers); }
        catch (HttpFieldsException refused) { return new(Fault("http.headers.invalid", refused.Message)); }
        var mediaType = ContentType;
        if (string.IsNullOrWhiteSpace(mediaType))
            mediaType = Body?.GetValueKind() == JsonValueKind.String ? "text/plain" : "application/json";

        var status = DesignerResult && StatusCode < 1 ? 200 : StatusCode;
        var response = new HttpResponse(status, mediaType, Body) { Headers = headers };
        var result = DesignerResult ? DesignerHttpResults.Response(status, Headers, headers, Body, ContentType) : Values.From(response);
        return new(DesignerResults.Complete(result).With(new RegisteredResponseEffect(Values.From(response))));
    }
}
