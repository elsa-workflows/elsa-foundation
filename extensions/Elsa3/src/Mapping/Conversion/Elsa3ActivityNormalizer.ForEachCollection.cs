using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Serialization.Core;
using Elsa3.Mapping.ActivityMap.Rewrites;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

internal sealed partial class Elsa3ActivityNormalizer
{
    private const string ForEachCollectionGuidance =
        "In Elsa 3, write Items as a JSON array of the values the passes get, such as [\"acme-a\", \"acme-b\"], or use an expression that returns a list, and run the migration again.";

    private const string ForEachObjectSyntax = "Object";

    /// <summary>
    /// The serializer options Elsa 3.6.3's <c>ObjectConverter</c> read JSON text with when no options were passed, as the
    /// literal evaluator did; the Object evaluator's options differ only in converters for numbers, which an item read
    /// as <c>object</c> does not use. Reference metadata is honoured, so <c>{"$id": "1", "$values": [...]}</c> is a list
    /// and an item <c>{"$ref": "1"}</c> is the item it names.
    /// </summary>
    private static readonly JsonSerializerOptions Elsa3CollectionTextOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReferenceHandler = ReferenceHandler.Preserve,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// A ForEach <c>Items</c> bound to a literal or an Object expression (#6010). Elsa 3.6.3 turned the value into text and
    /// converted the text to <c>ICollection&lt;object&gt;</c> with <c>ObjectConverter.ConvertTo</c>; the loop ran one pass
    /// for each item of the result:
    /// <list type="bullet">
    /// <item>text whose first character after white space is <c>[</c> or <c>{</c> was read as JSON (see
    /// <see cref="Elsa3CollectionTextOptions"/>); text it could not read that way faulted the loop;</item>
    /// <item>blank text gave no list, and the loop faulted;</item>
    /// <item>any other text gave its characters, one pass each, each pass reading a one-character string.</item>
    /// </list>
    /// The text is a string value as written, a JSON array or object value as its JSON (after Elsa 3 removed its
    /// <c>_type</c> metadata, <see cref="TryStripElsa3TypeMetadata"/>), and a bare value without the typed wrapper as
    /// <c>JsonElement.ToString()</c> (<c>InputJsonConverter</c>). A literal number or true/false gave no list and faulted;
    /// an Object expression gave their text, a number written in the host's culture. A wrapper without <c>typeName</c>,
    /// or an expression type in another letter case, was no input at all, and the loop faulted.
    /// The value converts to a literal holding the JSON array of the items Elsa 3 iterated. It is refused where Elsa 3
    /// faulted on every run or could not load the workflow, and where Elsa 4 cannot hold an item: half of a character
    /// outside the Basic Multilingual Plane, or a list that holds itself. Each case was replayed on Elsa 3.6.3
    /// (elsa-core <c>7eac7de6</c>).
    /// </summary>
    /// <remarks>Called for a literal with a value, a bare scalar (<see cref="Elsa3TypedValues.TryGetLiteral"/>) or an Object expression.</remarks>
    private static JsonElement? CheckForEachCollection(Elsa3RewriteContext context, string propertyName, JsonElement value)
    {
        const string NoInput = "so Elsa 3 read no value and the loop faulted every time it ran";
        string text;
        if (value.ValueKind != JsonValueKind.Object)
            // JsonElement.ToString(), as Elsa 3's InputJsonConverter read a bare value: True and False are capitalized.
            text = value.ToString();
        else
        {
            if (!value.TryGetProperty("typeName", out _))
                return Outside($"has no typeName, {NoInput}");
            Elsa3TypedValues.TryGetExpression(value, out var syntax, out var literal);
            if (syntax is not (Elsa3TypedValues.Literal or ForEachObjectSyntax))
                return Outside($"names its expression type '{syntax}' in a letter case Elsa 3 did not recognise, {NoInput}");
            var isObjectSyntax = syntax == ForEachObjectSyntax;
            switch (literal.ValueKind)
            {
                case JsonValueKind.String:
                    text = literal.GetString()!;
                    break;
                case JsonValueKind.Array or JsonValueKind.Object:
                    if (TryStripElsa3TypeMetadata(literal) is not { } stripped)
                        return Outside("holds JSON with a '_type' object around an 'items' or 'values' list, or with a repeated property name, which Elsa 3 could not load, so the workflow never ran");
                    text = stripped;
                    break;
                case JsonValueKind.True or JsonValueKind.False when isObjectSyntax:
                    text = literal.ToString();
                    break;
                case JsonValueKind.Number when isObjectSyntax:
                    // Elsa 3 read the number as a decimal and wrote it in the host's culture (DecimalConverter): a plain
                    // whole number reads the same in every culture; a sign, fraction or exponent may not.
                    if (literal.GetRawText() is not { } digits || !digits.All(char.IsAsciiDigit) || !literal.TryGetDecimal(out _))
                        return Outside("is an Object expression holding a number other than a plain whole number; Elsa 3 ran one pass for each character of the number as the Elsa 3 host's culture wrote it, which the workflow does not record");
                    text = digits;
                    break;
                default:
                    return Outside("is a number or a true/false literal, which Elsa 3 could not read as a list, so the loop faulted every time it ran");
            }
        }

        var first = text.TrimStart().FirstOrDefault();
        if (first is '[' or '{')
            return ReadJsonCollection(text);
        if (string.IsNullOrWhiteSpace(text))
            return Outside("is blank; Elsa 3 read it as no list, so the loop faulted every time it ran");
        if (text.Any(char.IsSurrogate))
            return Outside(SplitCharacter);

        return Fitted(writer =>
        {
            foreach (var character in text)
                writer.WriteStringValue(character.ToString());
        }) ?? Outside(SplitCharacter);

        JsonElement? ReadJsonCollection(string json)
        {
            ICollection<object?>? items;
            try
            {
                items = JsonSerializer.Deserialize<ICollection<object?>>(json, Elsa3CollectionTextOptions);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException)
            {
                // Elsa 3 wrapped any failure here in a TypeConversionException, which faulted the loop.
                items = null;
            }

            if (items is null)
                return Outside("starts as JSON, but Elsa 3 could not read it as a JSON array, so the loop faulted every time it ran");
            if (items.Any(item => item is not (null or JsonElement)))
                return Outside("is a JSON list that holds itself through a $ref; Elsa 3 gave the list itself to a pass, which Elsa 4 cannot hold");

            return Fitted(writer =>
            {
                foreach (var item in items)
                {
                    if (item is JsonElement element)
                        element.WriteTo(writer);
                    else
                        writer.WriteNullValue();
                }
            }) ?? Outside("holds text with half of a character outside the Basic Multilingual Plane, written as an escape, which Elsa 4 cannot hold");
        }

        // The typed value bound to a literal holding the array, or null when an item cannot be written as JSON text.
        JsonElement? Fitted(Action<Utf8JsonWriter> writeItems)
        {
            using var stream = new MemoryStream();
            try
            {
                using var writer = new Utf8JsonWriter(stream, new() { Encoder = JsonBaseline.Options.Encoder });
                writer.WriteStartArray();
                writeItems(writer);
                writer.WriteEndArray();
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                // A lone surrogate, which a JSON escape can carry into an item; JSON text cannot hold it.
                return null;
            }

            using var document = JsonDocument.Parse(stream.ToArray());
            // A bare value has no typed wrapper to keep; it becomes an Object literal, as a JSON array is in Elsa 3.
            var wrapper = value.ValueKind == JsonValueKind.Object ? value : Elsa3TypedValues.CreateLiteral("Object", text);
            return Elsa3TypedValues.WithExpression(wrapper, Elsa3TypedValues.Literal, document.RootElement);
        }

        JsonElement? Outside(string reason)
        {
            context.Error(ValueOutsideContract, $"Input '{propertyName}' {reason}.", ForEachCollectionGuidance, propertyName);
            return null;
        }
    }

    private const string SplitCharacter =
        "is text with a character outside the Basic Multilingual Plane, such as an emoji. Elsa 3 ran one pass for each character of text and split such a character into two halves, which Elsa 4 cannot hold";

    /// <summary>
    /// The JSON Elsa 3.6.3 read for a JSON array or object value: <c>ActivityConstructorContext.StripTypeMetadata</c> ran over
    /// the activity's JSON first and removed every <c>_type</c> property. Where an object with <c>_type</c> held an
    /// <c>items</c> or <c>values</c> list, it moved that list into the parent, which threw ("The node already has a
    /// parent"), as did a repeated property name, so Elsa 3 could not load the workflow: null then.
    /// </summary>
    private static string? TryStripElsa3TypeMetadata(JsonElement value)
    {
        try
        {
            var node = JsonNode.Parse(value.GetRawText());
            return IsTypeWrapper(node) || !Strip(node) ? null : node!.ToJsonString();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return null;
        }

        static bool IsTypeWrapper(JsonNode? node) =>
            node is JsonObject wrapper && wrapper.ContainsKey("_type") && (wrapper["items"] is JsonArray || wrapper["values"] is JsonArray);

        static bool Strip(JsonNode? node)
        {
            var children = node switch
            {
                JsonObject obj => obj.Select(property => property.Value).ToList(),
                JsonArray array => array.ToList(),
                _ => []
            };
            if (children.Any(child => IsTypeWrapper(child) || !Strip(child)))
                return false;
            (node as JsonObject)?.Remove("_type");
            return true;
        }
    }
}
