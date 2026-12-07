using System.Text.Encodings.Web;
using System.Text.Json;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// The values a <see cref="Log"/> step passes with its message (spec 1254 FR-005, FR-006): one per placeholder of the
/// Microsoft.Extensions.Logging template, by position from an array and by placeholder name from an object.
/// </summary>
internal static class LogTemplate
{
    // Log text is not markup: an object or list is written with its own characters, not as \u escapes.
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The values for <paramref name="message"/>'s placeholders, in order. Empty when there are no arguments, an empty
    /// object or an empty array: the logger then writes the message as it is, braces included.
    /// </summary>
    public static object?[] Values(string message, JsonElement? arguments)
    {
        if (arguments is not { } given || given.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return [];

        // A string that holds a JSON object (a Liquid template's output, for example) is that object, as in Elsa 3.
        if (given.ValueKind == JsonValueKind.String && ParseObject(given.GetString()) is { } parsed)
            given = parsed;

        if (given.ValueKind == JsonValueKind.Array && given.GetArrayLength() == 0 ||
            given.ValueKind == JsonValueKind.Object && !given.EnumerateObject().Any())
            return [];

        var placeholders = Placeholders(message);
        // The logger writes a message without placeholders as it is, whatever values come with it.
        if (placeholders.Count == 0)
            return [];

        switch (given.ValueKind)
        {
            case JsonValueKind.Array:
                var items = given.EnumerateArray().Select(Value).ToArray();
                return placeholders.Select((_, index) => index < items.Length ? items[index] : null).ToArray();
            case JsonValueKind.Object:
                var members = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var member in given.EnumerateObject())
                    members[member.Name] = Value(member.Value);
                return placeholders.Select(name => members.GetValueOrDefault(name)).ToArray();
            default:
                var single = Value(given);
                return placeholders.Select((_, index) => index == 0 ? single : null).ToArray();
        }
    }

    /// <summary>A JSON scalar as the matching .NET value; an object or array as its compact JSON text.</summary>
    public static object? Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => value.TryGetInt64(out var whole) ? whole : value.TryGetDecimal(out var exact) ? exact : value.GetDouble(),
        _ => JsonSerializer.Serialize(value, Compact),
    };

    /// <summary>
    /// The placeholder names of a message template, in order, as Microsoft.Extensions.Logging reads them: <c>{{</c> and
    /// <c>}}</c> are braces, a name ends at <c>,</c> (alignment) or <c>:</c> (format), and a leading <c>@</c> or <c>$</c>
    /// (a structured provider's capture hint) is not part of the name.
    /// </summary>
    internal static IReadOnlyList<string> Placeholders(string message)
    {
        var names = new List<string>();
        var index = 0;
        while (index < message.Length)
        {
            var open = message.IndexOf('{', index);
            if (open < 0) break;
            if (open + 1 < message.Length && message[open + 1] == '{')
            {
                index = open + 2;
                continue;
            }

            var close = message.IndexOf('}', open + 1);
            if (close < 0) break;
            var name = message[(open + 1)..close];
            var end = name.IndexOfAny([',', ':']);
            if (end >= 0) name = name[..end];
            names.Add(name.Trim().TrimStart('@', '$'));
            index = close + 1;
        }

        return names;
    }

    private static JsonElement? ParseObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.TrimStart()[0] != '{') return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
