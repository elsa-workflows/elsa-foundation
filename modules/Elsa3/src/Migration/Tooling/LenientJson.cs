using System.Text.Json;

namespace Elsa3.Migration.Tooling;

/// <summary>
/// Reads JSON as an export may hold it. Valid JSON can write half of a surrogate pair, which is no text: here it reads as
/// empty, where <see cref="JsonElement"/> throws. Of a repeated member the last one counts, as it does for the import.
/// </summary>
internal static class LenientJson
{
    public static IEnumerable<(string Name, JsonElement Value)> Members(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object ? value.EnumerateObject().Select(member => (Read(() => member.Name), member.Value)) : [];

    public static JsonElement? Member(JsonElement value, string name)
    {
        JsonElement? found = null;
        foreach (var member in Members(value))
            if (member.Name == name)
                found = member.Value;
        return found;
    }

    public static string? Text(JsonElement value, string member) => Member(value, member) is { ValueKind: JsonValueKind.String } text ? Text(text) : null;

    public static string Text(JsonElement value) => Read(() => value.GetString()!);

    private static string Read(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException)
        {
            return string.Empty;
        }
    }
}
