using System.Text.Json;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>
/// The stored shape of a <c>File</c> value (spec 1247 D1): exactly <c>name</c>, <c>fileName</c>, <c>contentType</c>,
/// <c>length</c> and <c>content</c>. A script sees a file without <c>content</c> (D3), so an object of the stored shape that
/// a script hands on is one it built: never a file.
/// </summary>
internal static class StoredFiles
{
    public const string ContentMember = "content";

    public const string ScriptBuiltMessage =
        "A script cannot create a file: files come from activity outputs, such as an HTTP Endpoint's Files. Pass on a file the script read instead.";

    /// <summary>Whether <paramref name="element"/> has the stored File shape.</summary>
    public static bool IsStoredFile(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return false;
        // Each of the five members exactly once: JSON allows a repeated key, which must not stand in for a missing one.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            var fits = property.Name switch
            {
                "name" or "fileName" or "contentType" or ContentMember => property.Value.ValueKind == JsonValueKind.String,
                "length" => property.Value.ValueKind == JsonValueKind.Number,
                _ => false
            };
            if (!fits || !seen.Add(property.Name))
                return false;
        }

        return seen.Count == 5;
    }

    /// <summary>
    /// Writes <paramref name="element"/> as a script sees it: every stored file without its <c>content</c>. The input budget
    /// counts this form, since a file's bytes never enter the script.
    /// </summary>
    public static void WriteProjected(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var file = IsStoredFile(element);
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    if (file && property.Name == ContentMember)
                        continue;
                    writer.WritePropertyName(property.Name);
                    WriteProjected(property.Value, writer);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    WriteProjected(item, writer);
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    /// <summary>Whether <paramref name="element"/> is or holds an object of the stored File shape.</summary>
    public static bool ContainsStoredFile(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => IsStoredFile(element) || element.EnumerateObject().Any(property => ContainsStoredFile(property.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(ContainsStoredFile),
        _ => false
    };
}
