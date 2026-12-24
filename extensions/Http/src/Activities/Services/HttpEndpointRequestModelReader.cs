using System.Text;
using System.Text.Unicode;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Http.Models;
using Elsa.Primitives.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Elsa.Activities.Http.Services;

/// <summary>What reading a live request gave: the durable model, or the status the request is refused with.</summary>
/// <param name="Model">The request model; null when the request is refused.</param>
/// <param name="RejectedStatus">413 when the body exceeds the cap, 400 when a multipart body is malformed; 0 when read.</param>
internal readonly record struct HttpEndpointRequestRead(HttpRequestModel? Model, int RejectedStatus)
{
    public static HttpEndpointRequestRead TooLarge => new(null, StatusCodes.Status413PayloadTooLarge);
    public static HttpEndpointRequestRead Malformed => new(null, StatusCodes.Status400BadRequest);
}

/// <summary>Projects a bounded live HTTP request into the durable request model shared by production and test ingress.</summary>
internal static class HttpEndpointRequestModelReader
{
    /// <summary>
    /// Reads the request body up to the byte cap and projects it: a <c>multipart/form-data</c> body becomes form fields
    /// and file values with no raw body kept, a url-encoded body keeps its text and gains its form fields, and any other
    /// body is UTF-8 text (spec 1247 D5). A body over the cap is refused before dispatch, as is a malformed multipart body.
    /// </summary>
    public static async ValueTask<HttpEndpointRequestRead> ReadAsync(
        HttpContext context,
        string endpointPath,
        IReadOnlyDictionary<string, string> routeValues,
        long maxBodyBytes,
        IReadOnlyCollection<string>? excludedHeaders = null,
        Action<bool>? observeUtf8Body = null)
    {
        if (maxBodyBytes < 0 || context.Request.ContentLength is { } declaredLength && declaredLength > maxBodyBytes)
            return HttpEndpointRequestRead.TooLarge;

        byte[]? bytes = null;
        if (context.Request.Body.CanRead)
        {
            bytes = await ReadBodyBoundedAsync(context.Request.Body, maxBodyBytes, context.RequestAborted);
            if (bytes is null)
                return HttpEndpointRequestRead.TooLarge; // Content-Length may be absent or inaccurate.
        }

        string? body = null;
        Dictionary<string, string[]>? form = null;
        List<WorkflowFile>? files = null;
        if (bytes is { Length: > 0 })
        {
            if (TryGetMultipartBoundary(context.Request.ContentType, out var boundary))
            {
                var parsed = await ReadMultipartAsync(bytes, boundary, context.RequestAborted);
                if (parsed is null)
                    return HttpEndpointRequestRead.Malformed;
                (form, files) = parsed.Value;
            }
            else
            {
                observeUtf8Body?.Invoke(Utf8.IsValid(bytes));
                body = Encoding.UTF8.GetString(bytes);
                if (IsUrlEncodedForm(context.Request.ContentType))
                    form = ReadUrlEncoded(body);
            }
        }

        var headers = context.Request.Headers
            .Where(header => excludedHeaders is null || !excludedHeaders.Contains(header.Key, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(header => header.Key, header => header.Value.Select(value => value ?? string.Empty).ToArray(), StringComparer.OrdinalIgnoreCase);
        var query = context.Request.Query
            .ToDictionary(item => item.Key, item => item.Value.Select(value => value ?? string.Empty).ToArray(), StringComparer.OrdinalIgnoreCase);

        // Parsed content is derived later by HttpEndpoint from Body/Form + Content-Type, so only the raw request travels.
        return new HttpEndpointRequestRead(new HttpRequestModel(
            Path: HttpEndpointStimulus.NormalizeTemplate(endpointPath),
            Method: context.Request.Method.ToUpperInvariant(),
            Headers: headers,
            Query: query,
            Body: body,
            RouteData: new Dictionary<string, string>(routeValues, StringComparer.OrdinalIgnoreCase),
            Form: form,
            Files: files), 0);
    }

    private static bool IsUrlEncodedForm(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var mediaType) &&
        mediaType.MediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);

    private static bool TryGetMultipartBoundary(string? contentType, out string boundary)
    {
        boundary = string.Empty;
        if (!MediaTypeHeaderValue.TryParse(contentType, out var mediaType) ||
            !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            return false;

        boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value ?? string.Empty;
        return true;
    }

    private static async ValueTask<(Dictionary<string, string[]>? Form, List<WorkflowFile>? Files)?> ReadMultipartAsync(
        byte[] bytes,
        string boundary,
        CancellationToken cancellationToken)
    {
        // RFC 2046 limits a boundary to 70 characters; a longer one is malformed (and would overrun the reader's buffer).
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 70)
            return null;

        var fields = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var files = new List<WorkflowFile>();
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var reader = new MultipartReader(boundary, stream);
            while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
                    !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase))
                    return null;

                using var content = new MemoryStream();
                await section.Body.CopyToAsync(content, cancellationToken);
                var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value ?? string.Empty;
                if (disposition.IsFileDisposition())
                {
                    var fileName = disposition.FileNameStar.HasValue
                        ? disposition.FileNameStar.Value
                        : HeaderUtilities.RemoveQuotes(disposition.FileName).Value;
                    files.Add(WorkflowFile.FromBytes(name, fileName, section.ContentType, content.GetBuffer().AsSpan(0, (int)content.Length)));
                }
                else
                {
                    if (!fields.TryGetValue(name, out var values))
                        fields[name] = values = [];
                    values.Add(Encoding.UTF8.GetString(content.GetBuffer(), 0, (int)content.Length));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            return null;
        }

        return (
            fields.Count == 0 ? null : fields.ToDictionary(item => item.Key, item => item.Value.ToArray(), StringComparer.Ordinal),
            files.Count == 0 ? null : files);
    }

    // The body is already bounded by the request size limit, so the reader's own count and length limits are lifted: a
    // form Elsa 3 parsed is parsed. Text the reader still refuses keeps its body, without fields, as before spec 1247.
    private static Dictionary<string, string[]>? ReadUrlEncoded(string body)
    {
        try
        {
            using var reader = new FormReader(body)
            {
                ValueCountLimit = int.MaxValue,
                KeyLengthLimit = int.MaxValue,
                ValueLengthLimit = int.MaxValue
            };
            return ToArrays(reader.ReadForm());
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static Dictionary<string, string[]>? ToArrays(Dictionary<string, StringValues> form) =>
        form.Count == 0
            ? null
            : form.ToDictionary(item => item.Key, item => item.Value.Select(value => value ?? string.Empty).ToArray(), StringComparer.Ordinal);

    private static async ValueTask<byte[]?> ReadBodyBoundedAsync(Stream body, long maxBodyBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBodyBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
