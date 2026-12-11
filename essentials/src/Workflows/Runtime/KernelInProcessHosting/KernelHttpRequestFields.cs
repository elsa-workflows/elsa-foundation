using System.Text;
using System.Text.Json.Nodes;
using Elsa.Primitives.Models;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Decodes request fields shared by live HTTP ingress and persisted workflow input.</summary>
internal static class KernelHttpRequestFields
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static bool IsJson(string mediaType) =>
        mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);

    // The strict decoder of a charset this runtime ships, strict UTF-8 without one, or null for one it does not know.
    internal static Encoding? EncodingOf(string? charset)
    {
        if (string.IsNullOrEmpty(charset)) return StrictUtf8;
        try { return Encoding.GetEncoding(charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Whether a content type is <c>multipart/form-data</c>.</summary>
    internal static bool IsMultipartForm(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var media) &&
        media.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The form fields and uploaded files of a bounded <c>multipart/form-data</c> body (spec 1247 D5), or null when the body
    /// is malformed. The fields read as the designer's ParsedContent does: one value as a string, several as an array. Each
    /// file is a file value in request order; a part whose file name is empty is a field.
    /// </summary>
    internal static async Task<(JsonObject Fields, JsonArray Files)?> ReadMultipartAsync(byte[] body, string? contentType,
        CancellationToken token)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out var media)) return null;
        // RFC 2046 limits a boundary to 70 characters; a longer one is malformed and would overrun the reader's buffer.
        var boundary = HeaderUtilities.RemoveQuotes(media.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 70) return null;

        var fields = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var files = new JsonArray();
        try
        {
            using var stream = new MemoryStream(body, writable: false);
            var reader = new MultipartReader(boundary, stream);
            while (await reader.ReadNextSectionAsync(token) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
                    !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase))
                    return null;
                using var content = new MemoryStream();
                await section.Body.CopyToAsync(content, token);
                var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value ?? "";
                if (disposition.IsFileDisposition())
                {
                    var fileName = disposition.FileNameStar.HasValue ? disposition.FileNameStar.Value : HeaderUtilities.RemoveQuotes(disposition.FileName).Value;
                    var file = WorkflowFile.FromBytes(name, fileName, section.ContentType, content.GetBuffer().AsSpan(0, (int)content.Length));
                    files.Add(new JsonObject
                    {
                        ["name"] = file.Name, ["fileName"] = file.FileName, ["contentType"] = file.ContentType,
                        ["length"] = file.Length, ["content"] = file.Content,
                    });
                }
                else
                {
                    if (!fields.TryGetValue(name, out var values)) fields[name] = values = [];
                    values.Add(Encoding.UTF8.GetString(content.GetBuffer(), 0, (int)content.Length));
                }
            }
        }
        catch (Exception malformed) when (malformed is IOException or InvalidDataException)
        {
            return null;
        }

        var form = new JsonObject();
        foreach (var (name, values) in fields)
            form[name] = values is [var single] ? JsonValue.Create(single) : new JsonArray([.. values.Select(value => (JsonNode)JsonValue.Create(value))]);
        return (form, files);
    }

    internal static List<KeyValuePair<string, string>> QueryPairs(string? queryString)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        foreach (var pair in new QueryStringEnumerable(queryString))
            pairs.Add(KeyValuePair.Create(pair.DecodeName().ToString(), pair.DecodeValue().ToString()));
        return pairs;
    }
}
