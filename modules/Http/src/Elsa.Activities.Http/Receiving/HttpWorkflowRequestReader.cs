using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Http.Headers;
using Elsa.Activities.Http.Routing;
using Elsa.Primitives.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace Elsa.Activities.Http.Receiving;

internal sealed record ReadHttpWorkflowRequest(HttpWorkflowRequest? Request, HttpRequestRefusal? Refusal = null);
internal sealed record HttpRequestRefusal(int StatusCode, string Message, bool Upload = false);

/// <summary>Reads and checks the bounded HTTP payload before it can reach workflow admission.</summary>
internal static class HttpWorkflowRequestReader
{
    internal static async Task<ReadHttpWorkflowRequest> ReadAsync(HttpRequest request, HttpWorkflowMatch match,
        string endpointPath, long maxRequestBodyBytes, CancellationToken token)
    {
        var options = match.Route.Options;
        var bound = options.RequestSizeLimit is { } limit && limit < maxRequestBodyBytes ? limit : maxRequestBodyBytes;
        IReadOnlyDictionary<string, string> query;
        IReadOnlyDictionary<string, string> headers;
        try { query = HttpFields.Query(HttpRequestFields.QueryPairs(request.QueryString.Value)); }
        catch (HttpFieldsException refused) { return Refused(414, refused.Message); }
        try { headers = HttpFields.RequestHeaders(request.Headers.SelectMany(field => field.Value.Select(value => KeyValuePair.Create(field.Key, value ?? "")))); }
        catch (HttpFieldsException refused) { return Refused(refused.OverBound ? 431 : 400, refused.Message); }

        JsonNode? body = null;
        IReadOnlyList<WorkflowFile>? files = null;
        string? bodyText = null;
        var formBody = false;
        if (request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
        {
            if (request.ContentLength > bound) return TooLarge(bound);
            var read = await ReadBodyAsync(request.Body, bound, token);
            if (read is null) return TooLarge(bound);
            if (read.Length > 0 && HttpRequestFields.IsMultipartForm(request.ContentType))
            {
                if (await HttpRequestFields.ReadMultipartAsync(read, request.ContentType, token) is not { } form)
                    return Refused(400, "the request body is not a valid multipart form");
                (body, files, formBody) = (form.Fields, form.Files.Count > 0 ? form.Files : null, true);
                if (options.UploadLimits.Check(form.Files) is { } refusal)
                    return new(null, new(refusal.StatusCode, refusal.Message, Upload: true));
            }
            else if (read.Length > 0)
            {
                var type = MediaTypeHeaderValue.TryParse(request.ContentType, out var media) ? media : null;
                if (type?.MediaType.Value is { } mediaType && mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
                {
                    var charset = type.Charset.Value?.Trim('"');
                    if (HttpRequestFields.EncodingOf(charset) is not { } encoding)
                        return Refused(415, $"this endpoint does not read text in the charset {charset}");
                    try { body = JsonValue.Create(encoding.GetString(read)); }
                    catch (DecoderFallbackException) { return Refused(400, $"the request body is not text in {encoding.WebName}"); }
                }
                else if (type?.MediaType.Value is not { } contentType || HttpRequestFields.IsJson(contentType))
                {
                    try { (body, bodyText) = (JsonNode.Parse(read), HttpRequestFields.StrictUtf8.GetString(read)); }
                    catch (Exception malformed) when (malformed is JsonException or DecoderFallbackException) { return Refused(400, "the request body is not JSON"); }
                }
                else return Refused(415, $"this endpoint reads JSON, text and multipart form bodies, not {type.MediaType}");
            }
        }

        return new(new HttpWorkflowRequest(request.Method, request.Path, body)
        {
            Query = query,
            Headers = headers,
            RouteValues = match.Values,
            EndpointPath = endpointPath,
            BodyText = bodyText,
            Files = files,
            FormBody = formBody
        });
    }

    private static ReadHttpWorkflowRequest Refused(int status, string message) => new(null, new(status, message));

    private static ReadHttpWorkflowRequest TooLarge(long bound) => Refused(413, $"the request body is over {bound:N0} bytes");

    private static async Task<byte[]?> ReadBodyAsync(Stream source, long bound, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (await source.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, bound - buffer.Length + 1)), token) is var count and > 0)
        {
            buffer.Write(chunk, 0, count);
            if (buffer.Length > bound) return null;
        }
        return buffer.ToArray();
    }
}
