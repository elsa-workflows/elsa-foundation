using System.Text.Json;

namespace Elsa.Http.Core.Contracts;

/// <summary>
/// Parses an inbound request body that was already read into a string, by its content type. The result is always a
/// <see cref="JsonElement"/>, which can be persisted, and never a CLR object graph.
/// </summary>
/// <remarks>
/// Semantics:
/// <list type="bullet">
/// <item><description><c>application/json</c>, <c>text/json</c>, or any <c>+json</c> suffix (e.g. <c>application/problem+json</c>) → the parsed <see cref="JsonElement"/>; malformed JSON yields <c>null</c> (never throws).</description></item>
/// <item><description><c>text/*</c> → a JSON string <see cref="JsonElement"/> wrapping the raw body.</description></item>
/// <item><description>Unknown or absent content type, or an empty body → <c>null</c>.</description></item>
/// </list>
/// A <c>charset</c> (or any other) parameter on the content type is tolerated — only the media type is inspected.
/// </remarks>
public interface IHttpRequestBodyParser
{
    /// <summary>
    /// Parses <paramref name="body"/> according to <paramref name="contentType"/>. Returns <c>null</c>
    /// for an absent/unknown content type, an empty body, or malformed JSON; never throws for bad input.
    /// </summary>
    JsonElement? Parse(string? contentType, string body);
}
