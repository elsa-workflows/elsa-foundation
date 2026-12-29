using System.Text;
using Elsa.Activities.Http.Headers;
using Elsa.Activities.Http.Receiving;
using Microsoft.AspNetCore.Http;

namespace Elsa.Activities.Http.StandaloneTriggers;

/// <summary>The request a standalone trigger captures, or the status it is refused with: 413 when the body is over the limit, 400 when it cannot be read.</summary>
internal readonly record struct StandaloneHttpRequestRead(HttpRequestModel? Model, int RefusedStatus = 0);

/// <summary>Reads a bounded live request into the durable model that a standalone trigger captures.</summary>
internal static class StandaloneHttpRequestReader
{
    public static async ValueTask<StandaloneHttpRequestRead> ReadAsync(
        HttpContext context,
        string endpointPath,
        IReadOnlyDictionary<string, string> routeValues,
        long maxBodyBytes)
    {
        var request = context.Request;
        if (maxBodyBytes < 0 || request.ContentLength > maxBodyBytes)
            return new(null, StatusCodes.Status413PayloadTooLarge);

        // A standalone trigger delivers the parsed body only; a multipart upload has none, so it is refused (spec 1247).
        if (HttpRequestFields.IsMultipartForm(request.ContentType))
            return new(null, StatusCodes.Status400BadRequest);

        byte[]? bytes = null;
        if (request.Body.CanRead)
        {
            bytes = await HttpWorkflowRequestReader.ReadBodyAsync(request.Body, maxBodyBytes, context.RequestAborted);
            if (bytes is null)
                return new(null, StatusCodes.Status413PayloadTooLarge);
        }

        string? body = null;
        if (bytes is { Length: > 0 })
        {
            try { body = HttpRequestFields.StrictUtf8.GetString(bytes); }
            catch (DecoderFallbackException) { return new(null, StatusCodes.Status400BadRequest); }
        }

        var headers = request.Headers
            .Where(header => !HttpFields.Credentials.Contains(header.Key))
            .ToDictionary(header => header.Key, header => header.Value.Select(value => value ?? string.Empty).ToArray(), StringComparer.OrdinalIgnoreCase);
        var query = request.Query
            .ToDictionary(item => item.Key, item => item.Value.Select(value => value ?? string.Empty).ToArray(), StringComparer.OrdinalIgnoreCase);

        return new(new HttpRequestModel(
            Path: HttpEndpointStimulus.NormalizeTemplate(endpointPath),
            Method: request.Method.ToUpperInvariant(),
            Headers: headers,
            Query: query,
            Body: body,
            RouteData: new Dictionary<string, string>(routeValues, StringComparer.OrdinalIgnoreCase)));
    }
}
