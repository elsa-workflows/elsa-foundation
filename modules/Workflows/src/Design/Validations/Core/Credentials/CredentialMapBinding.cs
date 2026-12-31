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
/// <c>({ Authorization: 'Bearer …' })</c> stores the credential as readably as a fixed map does. That reads the text only,
/// so it is a best effort: a key that an expression puts together and a map that is read from elsewhere are not found.
/// </remarks>
internal static class CredentialMapBinding
{
    /// <summary>
    /// Those of <paramref name="credentialKeys"/> that <paramref name="state"/> sets, spelled as the activity declares them,
    /// or null when the map can't be read, so nobody can tell.
    /// </summary>
    public static IReadOnlyList<string>? FindCredentialKeys(IReadOnlyList<string>? credentialKeys, ArgumentState? state)
    {
        if (credentialKeys is not { Count: > 0 } || state?.Value?.Value is not { } value)
            return [];

        try
        {
            return [.. credentialKeys.Where(key => Sets(value, key))];
        }
        // Valid JSON can escape half a surrogate pair. That is no text, and JsonElement says so only when it is read.
        catch (InvalidOperationException)
        {
            return null;
        }
    }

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

    /// <summary>Whether <paramref name="text"/> has <paramref name="key"/> in the place of a key, not as a value or in a read.</summary>
    private static bool WritesOut(string text, string key)
    {
        const string gap = @"(?:\s|//[^\n]*\n|/\*(?:[^*]|\*+[^*/])*\*+/)*";
        const string assigned = gap + @"(?:\?\?|\|\||&&|\+)?=[^=]";
        var name = Regex.Escape(key);
        var quoted = $@"\\?[""'`]{name}\\?[""'`]";
        string[] places =
        [
            $"{quoted}{gap}:",                                 // { "Authorization": … }
            $@"[{{,]{gap}{name}{gap}:",                        // { Authorization: … }
            $@"[{{,]{gap}\[{gap}{quoted}{gap}\]{gap}:",        // { ["Authorization"]: … }
            $@"[({{]{gap}{quoted}{gap},",                      // append("Authorization", …)
            $@"[\[,]{gap}\[{gap}{quoted}{gap},",               // [["Authorization", …]], but no list of names
            $@"\[{gap}{quoted}{gap}\]{assigned}",              // headers["Authorization"] = …
            $@"\.{name}{assigned}"                             // headers.Authorization = …
        ];
        return Regex.IsMatch(text, string.Join('|', places),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }
}
