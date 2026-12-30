using System.Text.Json;

namespace Elsa.Serialization.Core;

/// <summary>
/// Reads JSON that nobody has checked yet, such as an imported file. Valid JSON can write half of a surrogate pair, which is
/// no text: here it reads as empty, where <see cref="JsonElement"/> throws. Of a repeated member the last one counts, as it
/// does for the serializer.
/// </summary>
public static class LenientJson
{
    /// <summary>The members of an object; none for any other value.</summary>
    public static IEnumerable<(string Name, JsonElement Value)> Members(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object ? value.EnumerateObject().Select(member => (Read(() => member.Name), member.Value)) : [];

    /// <summary>The member with exactly this name, or null.</summary>
    public static JsonElement? Member(JsonElement value, string name)
    {
        JsonElement? found = null;
        foreach (var member in Members(value))
            if (member.Name == name)
                found = member.Value;
        return found;
    }

    /// <summary>The text of the member with exactly this name, or null when it is absent or no string.</summary>
    public static string? Text(JsonElement value, string member) => Member(value, member) is { ValueKind: JsonValueKind.String } text ? Text(text) : null;

    /// <summary>The text of a string value.</summary>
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
