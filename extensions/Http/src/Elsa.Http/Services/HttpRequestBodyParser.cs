using System.Text.Json;
using Elsa.Http.Core.Contracts;

namespace Elsa.Http.Services;

/// <summary>
/// Default <see cref="IHttpRequestBodyParser"/>: a stateless content-type dispatch that turns an
/// already-read inbound body string into a wire-safe <see cref="JsonElement"/>.
/// </summary>
/// <remarks>
/// <para>
/// Semantics: <c>application/json</c> / <c>text/json</c> / any <c>+json</c> suffix → parsed element
/// (malformed → <c>null</c>, never throws); <c>text/*</c> → string element; unknown/absent content
/// type or empty body → <c>null</c>. A <c>charset</c> (or other) parameter is tolerated.
/// </para>
/// </remarks>
public sealed class HttpRequestBodyParser : IHttpRequestBodyParser
{
    /// <inheritdoc />
    public JsonElement? Parse(string? contentType, string body)
    {
        if (string.IsNullOrEmpty(body))
            return null;

        var mediaType = GetMediaType(contentType);

        if (mediaType.Length == 0)
            return null;

        if (IsJson(mediaType))
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                // Wire-safe contract: malformed JSON yields null, never throws.
                return null;
            }
        }

        if (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            return JsonSerializer.SerializeToElement(body, Elsa.Serialization.Core.JsonBaseline.Options);

        return null;
    }

    /// <summary>Strips any parameters (e.g. <c>; charset=utf-8</c>) and returns the trimmed media type.</summary>
    private static string GetMediaType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return string.Empty;

        var separatorIndex = contentType.IndexOf(';');
        var mediaType = separatorIndex >= 0 ? contentType[..separatorIndex] : contentType;
        return mediaType.Trim();
    }

    /// <summary>True for <c>application/json</c>, <c>text/json</c>, and any <c>+json</c>-structured-suffix type.</summary>
    private static bool IsJson(string mediaType) =>
        mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
        || mediaType.Equals("text/json", StringComparison.OrdinalIgnoreCase)
        || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
}
