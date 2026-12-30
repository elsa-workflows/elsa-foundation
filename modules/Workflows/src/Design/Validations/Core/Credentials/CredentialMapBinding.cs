using System.Text.Json;
using System.Text.RegularExpressions;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Validations.Core.Credentials;

/// <summary>
/// The part of the credential-literal rule for an input that holds a map, such as the headers of an HTTP request: the
/// activity declares which keys carry a credential, and the definition may not set them.
/// </summary>
/// <remarks>
/// A fixed map is judged by its keys. An expression is judged by the keys its text writes out, because
/// <c>({ Authorization: 'Bearer …' })</c> stores the credential as readably as a fixed map does. Not found here: a key that
/// an expression puts together, and a map that is read from a variable, an input or a result.
/// </remarks>
internal static class CredentialMapBinding
{
    /// <summary>Those of <paramref name="credentialKeys"/> that <paramref name="state"/> sets, spelled as the activity declares them.</summary>
    public static IReadOnlyList<string> FindCredentialKeys(IReadOnlyList<string>? credentialKeys, ArgumentState? state) =>
        credentialKeys is { Count: > 0 } && state?.Value?.Value is { } value
            ? [.. credentialKeys.Where(key => Sets(value, key))]
            : [];

    private static bool Sets(JsonElement value, string key) => value.ValueKind switch
    {
        // A portable expression is an object that carries its text in "source".
        JsonValueKind.Object => value.EnumerateObject().Any(entry =>
            entry.Name.Trim().Equals(key, StringComparison.OrdinalIgnoreCase) ||
            entry.NameEquals("source") && entry.Value.ValueKind == JsonValueKind.String && WritesOut(entry.Value.GetString()!, key)),
        // Studio saves a fixed map as JSON text.
        JsonValueKind.String => ReadObject(value.GetString()!) is { } map ? Sets(map, key) : WritesOut(value.GetString()!, key),
        _ => false
    };

    private static JsonElement? ReadObject(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<JsonElement>(text, JsonBaseline.Options) is { ValueKind: JsonValueKind.Object } map ? map : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Quoted ("Authorization"), as a member of an object ({ Authorization: … }) or assigned (headers.Authorization = …).
    // The bare word is no key: it can name a variable or be a part of another key.
    private static bool WritesOut(string text, string key)
    {
        var name = Regex.Escape(key);
        return Regex.IsMatch(text, $@"[""'`]{name}\\?[""'`]|[{{,]\s*{name}\s*:|\.{name}\s*=[^=]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }
}
