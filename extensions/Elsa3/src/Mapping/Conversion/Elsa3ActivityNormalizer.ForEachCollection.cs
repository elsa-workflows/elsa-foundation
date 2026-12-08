using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Serialization.Core;
using Elsa3.Mapping.ActivityMap.Rewrites;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

internal sealed partial class Elsa3ActivityNormalizer
{
    private const string ForEachCollectionGuidance =
        "In Elsa 3, write Items as a JSON array of the values the passes get, such as [\"acme-a\", \"acme-b\"], or use an expression that returns a list, and run the migration again.";

    /// <summary>
    /// The serializer options Elsa 3.6.3's <c>ObjectConverter</c> read JSON text with when no options were passed, as the
    /// literal evaluator did: reference metadata is honoured, so <c>{"$id": "1", "$values": [...]}</c> is a list and an
    /// item <c>{"$ref": "1"}</c> is the item it names.
    /// </summary>
    private static readonly JsonSerializerOptions Elsa3CollectionTextOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReferenceHandler = ReferenceHandler.Preserve,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// A literal ForEach <c>Items</c> (#6010). Elsa 3.6.3 converted the literal to <c>ICollection&lt;object&gt;</c> with
    /// <c>ObjectConverter.ConvertTo</c>, and the loop ran one pass for each item of the result:
    /// <list type="bullet">
    /// <item>text whose first character after white space is <c>[</c> or <c>{</c> was read as JSON (see
    /// <see cref="Elsa3CollectionTextOptions"/>); text it could not read that way faulted the loop;</item>
    /// <item>blank text gave no list, and the loop faulted;</item>
    /// <item>any other text gave its characters, one pass each, each pass reading a one-character string;</item>
    /// <item>a literal number or <c>true</c>/<c>false</c> faulted the loop. A JSON array or object literal was read as
    /// its text, and a bare value without the typed wrapper as its text too (<c>InputJsonConverter</c>).</item>
    /// </list>
    /// The literal converts to the JSON array of the items Elsa 3 iterated. It is refused where Elsa 3 faulted on every
    /// run, and where Elsa 4 cannot hold an item: half of a character outside the Basic Multilingual Plane, or a list
    /// that holds itself. Each case was replayed on Elsa 3.6.3 (elsa-core <c>7eac7de6</c>).
    /// </summary>
    /// <remarks>Called for a value <see cref="Elsa3TypedValues.TryGetLiteral"/> accepts: a literal with a value, or a bare scalar.</remarks>
    private static JsonElement? CheckForEachCollection(Elsa3RewriteContext context, string propertyName, JsonElement value)
    {
        string text;
        if (value.ValueKind != JsonValueKind.Object)
            // JsonElement.ToString(), as Elsa 3's InputJsonConverter read a bare value: True and False are capitalized.
            text = value.ToString();
        else if (value.GetProperty("expression").GetProperty("value") is { ValueKind: JsonValueKind.String } literalText)
            text = literalText.GetString()!;
        else if (value.GetProperty("expression").GetProperty("value") is { ValueKind: JsonValueKind.Array or JsonValueKind.Object } literalJson)
            text = literalJson.GetRawText();
        else
            return Refuse("is a number or a true/false literal, which Elsa 3 could not read as a list, so the loop faulted every time it ran");

        var first = text.TrimStart().FirstOrDefault();
        if (first is '[' or '{')
            return ReadJsonCollection(text);
        if (string.IsNullOrWhiteSpace(text))
            return Refuse("is blank; Elsa 3 read it as no list, so the loop faulted every time it ran");
        if (text.Any(char.IsSurrogate))
            return Refuse("is text with a character outside the Basic Multilingual Plane, such as an emoji. Elsa 3 ran one pass for each character of text and split such a character into two halves, which Elsa 4 cannot hold");

        return Fitted(writer =>
        {
            foreach (var character in text)
                writer.WriteStringValue(character.ToString());
        });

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
                return Refuse("starts as JSON, but Elsa 3 could not read it as a JSON array, so the loop faulted every time it ran");
            if (items.Any(item => item is not (null or JsonElement)))
                return Refuse("is a JSON list that holds itself through a $ref; Elsa 3 gave the list itself to a pass, which Elsa 4 cannot hold");

            return Fitted(writer =>
            {
                foreach (var item in items)
                {
                    if (item is JsonElement element)
                        element.WriteTo(writer);
                    else
                        writer.WriteNullValue();
                }
            });
        }

        JsonElement Fitted(Action<Utf8JsonWriter> writeItems)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new() { Encoder = JsonBaseline.Options.Encoder }))
            {
                writer.WriteStartArray();
                writeItems(writer);
                writer.WriteEndArray();
            }

            using var document = JsonDocument.Parse(stream.ToArray());
            // A bare value has no typed wrapper to keep; it becomes an Object literal, as a JSON array is in Elsa 3.
            var wrapper = value.ValueKind == JsonValueKind.Object ? value : Elsa3TypedValues.CreateLiteral("Object", text);
            return Elsa3TypedValues.WithExpression(wrapper, Elsa3TypedValues.Literal, document.RootElement);
        }

        JsonElement? Refuse(string reason)
        {
            context.Error(ValueOutsideContract, $"Input '{propertyName}' {reason}.", ForEachCollectionGuidance, propertyName);
            return null;
        }
    }
}
