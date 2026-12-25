using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Serialization.Core;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Models;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

internal sealed partial class Elsa3ActivityNormalizer
{
    private const string ForEachCollectionGuidance =
        "In Elsa 3, set Items to a JavaScript expression that returns the items the loop runs over, such as return ['acme-a', 'acme-b'];, or, in the definition's JSON, write Items as a JSON array of those items, such as [\"acme-a\", \"acme-b\"], and run the migration again.";

    private const string ForEachWrapperGuidance =
        "In Elsa 3, set Items again in the designer, which writes its typeName and expression type, or write it as a JSON array of the items the loop runs over, such as [\"acme-a\", \"acme-b\"], and run the migration again.";

    private const string ForEachDefinitionGuidance =
        """In the Elsa 3 definition's JSON, write Items as {"typeName": "Object", "expression": {"type": "Literal", "value": "[\"acme-a\", \"acme-b\"]"}}, with the items the loop runs over, and run the migration again.""";

    private const string SplitCharacterMessage =
        "is text with a character outside the Basic Multilingual Plane, such as an emoji. Elsa 3 ran one pass for each character of text and split such a character into two halves, which Elsa 4 cannot hold";

    private const string TypeWrapperMessage =
        "holds JSON with a '_type' object around an 'items' or 'values' list, or with a repeated property name, which Elsa 3 could not load, so the workflow never ran";

    private const string EscapedHalfMessage =
        "holds an escaped half of a character outside the Basic Multilingual Plane, which Elsa 3 could not load, so the workflow never ran";

    private const string ForEachObjectSyntax = "Object";

    /// <summary>Elsa 3's obsolete name for the Object expression type, which it evaluated the same way.</summary>
    private const string ForEachJsonSyntax = "Json";

    /// <summary>
    /// Whether Elsa 3 read a ForEach <c>Items</c> binding as a value, or as no input at all: a bare value, a wrapper
    /// without <c>typeName</c>, expression or expression type, or one whose expression type is <c>Literal</c>,
    /// <c>Object</c> or <c>Json</c> in any letter case. A script or variable binding is not one, unless it holds an
    /// escaped half of a character outside the Basic Multilingual Plane, which Elsa 3 could not load.
    /// </summary>
    private static bool IsElsa3CollectionValue(JsonElement value)
    {
        // Elsa 3 could not load such a binding, whatever its expression type; the check refuses it.
        if (HoldsEscapedHalfCharacter(value))
            return true;
        if (value.ValueKind != JsonValueKind.Object)
            return value.ValueKind != JsonValueKind.Null;
        if (!value.TryGetProperty("typeName", out _) ||
            !value.TryGetProperty("expression", out var expression) || expression.ValueKind != JsonValueKind.Object ||
            !expression.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            return true;
        var syntax = type.GetString();
        return string.Equals(syntax, Elsa3TypedValues.Literal, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(syntax, ForEachObjectSyntax, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(syntax, ForEachJsonSyntax, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A ForEach <c>Items</c> that Elsa 3 read as a value (#6010, <see cref="IsElsa3CollectionValue"/>). Elsa 3.6.3 turned
    /// the value into text and converted the text to <c>ICollection&lt;object&gt;</c> with <c>ObjectConverter.ConvertTo</c>;
    /// the loop ran one pass for each item of the result:
    /// <list type="bullet">
    /// <item>text whose first character after white space is <c>[</c> or <c>{</c> was read as JSON, with its reference
    /// metadata (see <see cref="ReadElsa3Collection"/>); text it could not read that way faulted the loop;</item>
    /// <item>blank text gave no list, and the loop faulted;</item>
    /// <item>any other text gave its characters, one pass each, each pass reading a one-character string.</item>
    /// </list>
    /// The text is a string value as written, a JSON array or object value as its JSON (after Elsa 3 removed its
    /// <c>_type</c> metadata, <see cref="TryStripElsa3TypeMetadata"/>), and a bare value without the typed wrapper as
    /// <c>JsonElement.ToString()</c> (<c>InputJsonConverter</c>). Elsa 3 read a bare value once when it loaded the
    /// workflow, where a failure failed the import. It stored the list that gave as a JSON array, whose writer wrote each
    /// half of a character outside the Basic Multilingual Plane as U+FFFD, and read that array again each time the loop
    /// ran. A literal number or true/false gave no list and faulted. An Object expression gave a true/false as its text
    /// and a number as a decimal written in the host's culture. An expression type of
    /// JSON null was <c>Literal</c>. A wrapper without <c>typeName</c>, expression, expression type or value, or with an
    /// expression type in another letter case, was no input at all, and the loop faulted.
    /// The value converts to a literal holding the JSON array of the items Elsa 3 iterated. It is refused where Elsa 3
    /// faulted on every run or could not load the workflow, where the items depended on the Elsa 3 host's culture, and
    /// where Elsa 4 cannot hold an item: half of a character outside the Basic Multilingual Plane, or a list that holds
    /// itself. A binding with an escaped half of such a character is refused too: Elsa 3 could not load it. In a loop
    /// without a body, or with an empty one (<see cref="HasBody"/>), no activity read an item: where only the host's
    /// culture or an item Elsa 4 cannot hold stands in the way, it converts to an empty list. Each case was replayed on
    /// Elsa 3.6.3 (elsa-core <c>7eac7de6</c>).
    /// </summary>
    private static JsonElement? CheckForEachCollection(Elsa3RewriteContext context, string propertyName, JsonElement value)
    {
        const string NoInput = "so Elsa 3 read no value and the loop faulted every time it ran";
        // A bare value, without the typed wrapper: Elsa 3 read it when it loaded the workflow, then read the list it gave
        // again each time the loop ran.
        var bare = value.ValueKind != JsonValueKind.Object;
        var withoutBody = !HasBody(context.Activity);
        if (HoldsEscapedHalfCharacter(value))
            return Outside(EscapedHalfMessage, ForEachDefinitionGuidance);
        string text;
        // A JSON value as written, whose spelling the converted literal keeps when Elsa 3 read it unchanged.
        JsonElement? written = null;
        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                written = value;
                // A bare JSON array: Elsa 3 read its JSON as text, after removing its _type metadata.
                if (TryStripElsa3TypeMetadata(value) is not { } bareText)
                    return Outside(TypeWrapperMessage, ForEachDefinitionGuidance);
                text = bareText;
                break;
            case not JsonValueKind.Object:
                // JsonElement.ToString(), as Elsa 3's InputJsonConverter read a bare value: True and False are capitalized.
                text = value.ToString();
                break;
            default:
                // Elsa 3 removed _type metadata from the whole binding as it loaded the workflow.
                if (TryStripElsa3TypeMetadata(value) is null)
                    return Outside(TypeWrapperMessage, ForEachDefinitionGuidance);
                if (!value.TryGetProperty("typeName", out _))
                    return Outside($"has no typeName, {NoInput}", ForEachWrapperGuidance);
                if (!value.TryGetProperty("expression", out var expression))
                    return Outside($"has no expression, {NoInput}", ForEachWrapperGuidance);
                if (expression.ValueKind != JsonValueKind.Object)
                    return Outside("has an expression that is not a JSON object, which Elsa 3 could not load, so the workflow never ran", ForEachDefinitionGuidance);
                if (!expression.TryGetProperty("type", out var type))
                    return Outside($"has no expression type, {NoInput}", ForEachWrapperGuidance);
                if (type.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                    return Outside("names its expression type with a JSON value that is not text, which Elsa 3 could not load, so the workflow never ran", ForEachDefinitionGuidance);
                // Elsa 3 read an expression type of null as Literal.
                var syntax = type.GetString() ?? Elsa3TypedValues.Literal;
                if (syntax is not (Elsa3TypedValues.Literal or ForEachObjectSyntax or ForEachJsonSyntax))
                    return Outside($"names its expression type '{syntax}' in a letter case Elsa 3 did not recognise, {NoInput}", ForEachWrapperGuidance);
                if (!expression.TryGetProperty("value", out var literal) || literal.ValueKind == JsonValueKind.Null)
                    return Outside($"holds no value, {NoInput}", code: NullUnconvertible);
                var isObjectSyntax = syntax is ForEachObjectSyntax or ForEachJsonSyntax;
                switch (literal.ValueKind)
                {
                    case JsonValueKind.String:
                        text = literal.GetString()!;
                        break;
                    case JsonValueKind.Array or JsonValueKind.Object:
                        written = literal;
                        if (TryStripElsa3TypeMetadata(literal) is not { } stripped)
                            return Outside(TypeWrapperMessage, ForEachDefinitionGuidance);
                        text = stripped;
                        break;
                    case JsonValueKind.True or JsonValueKind.False when isObjectSyntax:
                        text = literal.ToString();
                        break;
                    case JsonValueKind.Number when isObjectSyntax:
                    {
                        // Elsa 3 read the number as a decimal and wrote it in its host's culture (DecimalConverter). A
                        // decimal written with digits alone, such as 100 for 1e2, reads the same in every culture.
                        if (!literal.TryGetDecimal(out var number))
                            return Outside("is an Object expression holding a number too large for a decimal, which Elsa 3 could not load, so the workflow never ran", ForEachDefinitionGuidance);
                        text = number.ToString(CultureInfo.InvariantCulture);
                        if (!text.All(char.IsAsciiDigit))
                            return withoutBody
                                ? NoPass()
                                : Outside("is an Object expression holding a number Elsa 3 wrote with a sign or a decimal separator. Elsa 3 ran one pass for each character of the number as its host's culture wrote it, which the workflow does not record");
                        break;
                    }
                    case JsonValueKind.Number when !literal.TryGetDecimal(out _):
                        return Outside("is a number too large for a decimal, which Elsa 3 could not load, so the workflow never ran", ForEachDefinitionGuidance);
                    default:
                        return Outside("is a number or a true/false literal, which Elsa 3 could not read as a list, so the loop faulted every time it ran");
                }

                break;
        }

        var first = text.TrimStart().FirstOrDefault();
        if (first is '[' or '{')
            return ReadJsonCollection(text);
        if (string.IsNullOrWhiteSpace(text))
            return Outside("is blank; Elsa 3 read it as no list, so the loop faulted every time it ran");
        // Elsa 3 split a character outside the Basic Multilingual Plane into two halves. A bare value's second read found
        // U+FFFD for each half, which Elsa 4 holds; a literal's or Object expression's passes read the halves themselves.
        if (!bare && text.Any(char.IsSurrogate))
            return withoutBody ? NoPass() : Outside(SplitCharacterMessage);

        return Fitted(writer =>
        {
            writer.WriteStartArray();
            foreach (var character in text)
                writer.WriteStringValue(char.IsSurrogate(character) ? "\uFFFD" : character.ToString());
            writer.WriteEndArray();
        }) ?? Outside(SplitCharacterMessage);

        JsonElement? ReadJsonCollection(string json)
        {
            switch (ReadElsa3Collection(json, out var items))
            {
                case Elsa3CollectionText.Unreadable when bare:
                    return Outside("starts as JSON, but Elsa 3 could not read it as a JSON array when it loaded the workflow, so the workflow never ran", ForEachDefinitionGuidance);
                case Elsa3CollectionText.Unreadable:
                    // Elsa 3 wrapped any failure here in a TypeConversionException, which faulted the loop.
                    return Outside("starts as JSON, but Elsa 3 could not read it as a JSON array, so the loop faulted every time it ran");
                case Elsa3CollectionText.HoldsItself when bare:
                    return Outside("is a JSON list that holds itself through a $ref, which Elsa 3 could not load, so the workflow never ran", ForEachDefinitionGuidance);
                case Elsa3CollectionText.HoldsItself:
                    return withoutBody ? NoPass() : Outside("is a JSON list that holds itself through a $ref; Elsa 3 gave the list itself to a pass, which Elsa 4 cannot hold");
            }

            if (items.Any(HoldsEscapedHalfCharacter))
            {
                if (bare)
                    return Outside(EscapedHalfMessage, ForEachDefinitionGuidance);
                return withoutBody
                    ? NoPass()
                    : Outside("holds an escaped half of a character outside the Basic Multilingual Plane, which Elsa 3 could not run and Elsa 4 cannot hold");
            }

            if (bare)
            {
                // Elsa 3 stored the list a bare value gave as a JSON array and loaded it again, which removed its _type
                // metadata and failed on a _type list wrapper or a repeated name; each run then read the array again, where
                // an item a $ref had repeated repeated its $id, and the read failed.
                if (TryStripElsa3TypeMetadata(ParsedText(AsJsonArray(items))) is not { } stored)
                    return Outside(TypeWrapperMessage, ForEachDefinitionGuidance);
                if (ReadElsa3Collection(stored, out items) != Elsa3CollectionText.Read)
                    return Outside("is a bare value Elsa 3 read once when it loaded the workflow and again each time the loop ran; the second read failed on the list the first gave, so the loop faulted every time it ran", ForEachDefinitionGuidance);
            }

            // The list as written when Elsa 3 read it unchanged, so the literal keeps its spelling.
            var original = written ?? ParsedText(json);
            var unchanged = original.ValueKind == JsonValueKind.Array && original.GetArrayLength() == items.Count &&
                            original.EnumerateArray().Zip(items).All(pair => JsonCanonicalForm.Equals(pair.First, pair.Second));
            return Fitted(writer =>
            {
                if (unchanged)
                {
                    writer.WriteRawValue(original.GetRawText(), skipInputValidation: true);
                    return;
                }

                writer.WriteStartArray();
                foreach (var item in items)
                    writer.WriteRawValue(item.GetRawText(), skipInputValidation: true);
                writer.WriteEndArray();
            });
        }

        // A loop without a body, or with an empty one: the empty list, as no activity read an item.
        JsonElement? NoPass() => Fitted(writer =>
        {
            writer.WriteStartArray();
            writer.WriteEndArray();
        });

        // The typed value bound to a literal holding the array, or null when an item cannot be written as JSON text.
        JsonElement? Fitted(Action<Utf8JsonWriter> writeArray)
        {
            using var stream = new MemoryStream();
            try
            {
                using var writer = new Utf8JsonWriter(stream, new() { Encoder = JsonBaseline.Options.Encoder });
                writeArray(writer);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                // A lone surrogate, which a JSON escape can carry into an item; JSON text cannot hold it.
                return null;
            }

            using var document = JsonDocument.Parse(stream.ToArray());
            // A bare value has no typed wrapper to keep; it becomes an Object literal, as a JSON array is in Elsa 3.
            var wrapper = bare ? Elsa3TypedValues.CreateLiteral("Object", text) : value;
            return Elsa3TypedValues.WithExpression(wrapper, Elsa3TypedValues.Literal, document.RootElement);
        }

        JsonElement? Outside(string reason, string guidance = ForEachCollectionGuidance, string code = ValueOutsideContract)
        {
            context.Error(code, $"Input '{propertyName}' {reason}.", guidance, propertyName);
            return null;
        }
    }

    /// <summary>
    /// A ParallelForEach <c>Items</c> that Elsa 3 read as a value (<see cref="IsElsa3CollectionValue"/>). It took text for no
    /// list and completed at once without a pass (#5832), as it did for null, which leaves the collection unset.
    /// </summary>
    private static JsonElement? CheckParallelForEachValue(Elsa3RewriteContext context, string propertyName, JsonElement value)
    {
        if (HoldsEscapedHalfCharacter(value))
            context.Error(ValueOutsideContract, $"Input '{propertyName}' {EscapedHalfMessage}.", ForEachDefinitionGuidance, propertyName);
        else if (!Elsa3TypedValues.IsNullLiteral(value))
            context.Error(ValueOutsideContract,
                $"Input '{propertyName}' is a value, not an expression that computes the items. Elsa 3 read a value here as text, which is not a list, so the ParallelForEach ran no pass and the workflow went on. Elsa 4 would read the text itself: a list runs a pass for each item, anything else faults the loop.",
                "Decide whether the loop should run. If so, set Items in Elsa 3 to a JavaScript expression that returns the items, such as return ['acme-a', 'acme-b'];, and run the migration again. If not, remove the ParallelForEach.",
                propertyName);
        return null;
    }

    /// <summary>
    /// Whether the ForEach has a body that runs an activity: a <c>Body</c> property, in any letter case as the conversion
    /// reads members, that is not JSON null and not an empty Flowchart or Sequence (<see cref="IsEmptyBody"/>), which the
    /// Elsa 3 designer writes for a port nobody touched. Without a body, Elsa 3 completed the loop at its first item
    /// (<c>ForEach&lt;T&gt;.HandleIteration</c>) and Elsa 4 completes it before any pass
    /// (<c>ForEach.ExecuteStructureAsync</c>); an empty body completed each pass at once. Either way no activity read an
    /// item.
    /// </summary>
    private static bool HasBody(Elsa3Activity activity) =>
        activity.AdditionalProperties?.Any(property =>
            StringComparer.OrdinalIgnoreCase.Equals(property.Key, "Body") && property.Value.ValueKind != JsonValueKind.Null &&
            !IsEmptyBody(property.Value)) == true;

    /// <summary>
    /// Whether a body ran no activity on Elsa 3.6.3. A Flowchart's converter (<c>FlowchartJsonConverter</c>) read only a
    /// lower-case <c>activities</c>, and ran none when it was missing, null or empty. A Sequence's <c>Activities</c> was
    /// bound in any letter case, the last such member winning, and faulted every pass when it was null, so it is empty
    /// when it has no such member or the last one is an empty list. Anything else, including a body that is not a JSON
    /// object, counts as a body, so the checks for a loop with a body apply.
    /// </summary>
    private static bool IsEmptyBody(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            return false;
        switch (type.GetString())
        {
            case "Elsa.Flowchart":
                return !body.TryGetProperty("activities", out var activities) || activities.ValueKind == JsonValueKind.Null ||
                       activities.ValueKind == JsonValueKind.Array && activities.GetArrayLength() == 0;
            case "Elsa.Sequence":
                var last = body.EnumerateObject()
                    .LastOrDefault(property => StringComparer.OrdinalIgnoreCase.Equals(property.Name, "activities"));
                return last.Value.ValueKind == JsonValueKind.Undefined ||
                       last.Value.ValueKind == JsonValueKind.Array && last.Value.GetArrayLength() == 0;
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether a JSON escape in the binding writes half of a character outside the Basic Multilingual Plane, in a value or
    /// a property name. Elsa 3 read the definition's strings with System.Text.Json, which refused such text: the import
    /// failed ("Cannot read incomplete UTF-16 JSON text").
    /// </summary>
    private static bool HoldsEscapedHalfCharacter(JsonElement value)
    {
        try
        {
            using var writer = new Utf8JsonWriter(Stream.Null);
            value.WriteTo(writer);
            return false;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return true;
        }
    }

    // The JSON array Elsa 3 wrote for a list it had read: each item's names and text unescaped.
    private static string AsJsonArray(List<JsonElement> items)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new() { Encoder = JsonBaseline.Options.Encoder }))
        {
            writer.WriteStartArray();
            foreach (var item in items)
                item.WriteTo(writer);
            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static JsonElement ParsedText(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private enum Elsa3CollectionText
    {
        Read,
        Unreadable,
        HoldsItself
    }

    /// <summary>
    /// The items Elsa 3.6.3 read from JSON text into <c>ICollection&lt;object&gt;</c>, with <c>ReferenceHandler.Preserve</c>
    /// as its <c>ObjectConverter</c> set it, reproduced from System.Text.Json 10, the runtime Elsa 3.6.3 ran on
    /// (<c>JsonSerializer.Read.HandleMetadata.cs</c>, <c>TryHandleReferenceFromJsonElement</c>):
    /// <list type="bullet">
    /// <item>a JSON array is the list; a JSON object is a list only as <c>{"$id": "…", "$values": [...]}</c>, whose id
    /// names the list itself;</item>
    /// <item>each object item is read property by property, matching names as written, before escapes are read: a
    /// <c>$id</c> with a text value names the item and ends the read; a <c>$ref</c> as the first property, with a text
    /// value naming an earlier item, makes the item that one and must stand alone;</item>
    /// <item>any other property, and any nested value, is plain data.</item>
    /// </list>
    /// Text that breaks these rules threw, as did a repeated id, and Elsa 3 faulted the loop: <c>Unreadable</c>. A
    /// <c>$ref</c> to the list gave the list to a pass: <c>HoldsItself</c>. Each rule was replayed on Elsa 3.6.3.
    /// </summary>
    private static Elsa3CollectionText ReadElsa3Collection(string json, out List<JsonElement> items)
    {
        items = [];
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return Elsa3CollectionText.Unreadable;
        }

        using (document)
        {
            try
            {
                return ReadElsa3Collection(document.RootElement, items);
            }
            catch (InvalidOperationException)
            {
                // An escaped half of a character in a list's metadata name or in an id: System.Text.Json threw reading it.
                return Elsa3CollectionText.Unreadable;
            }
        }
    }

    private static Elsa3CollectionText ReadElsa3Collection(JsonElement root, List<JsonElement> items)
    {
        // An id names an earlier item; null names the list itself.
        var named = new Dictionary<string, JsonElement?>(StringComparer.Ordinal);
        JsonElement list;
        if (root.ValueKind == JsonValueKind.Array)
            list = root;
        else if (root.ValueKind == JsonValueKind.Object && root.EnumerateObject().ToArray() is [var id, var values] &&
                 id.NameEquals("$id") && id.Value.ValueKind == JsonValueKind.String &&
                 values.NameEquals("$values") && values.Value.ValueKind == JsonValueKind.Array)
        {
            named[id.Value.GetString()!] = null;
            list = values.Value;
        }
        else
            return Elsa3CollectionText.Unreadable;

        var holdsItself = false;
        foreach (var element in list.EnumerateArray())
        {
            var item = element.Clone();
            if (item.ValueKind == JsonValueKind.Object)
            {
                var position = 0;
                var isReference = false;
                JsonElement? target = null;
                foreach (var (name, value) in PropertiesAsWritten(item))
                {
                    position++;
                    if (isReference)
                        return Elsa3CollectionText.Unreadable;
                    if (name == "$id")
                    {
                        if (value.ValueKind != JsonValueKind.String || !named.TryAdd(value.GetString()!, item))
                            return Elsa3CollectionText.Unreadable;
                        break;
                    }

                    if (name == "$ref")
                    {
                        if (position > 1 || value.ValueKind != JsonValueKind.String || !named.TryGetValue(value.GetString()!, out target))
                            return Elsa3CollectionText.Unreadable;
                        isReference = true;
                    }
                }

                if (isReference)
                {
                    if (target is { } earlier)
                        item = earlier;
                    else
                        holdsItself = true;
                }
            }

            items.Add(item);
        }

        return holdsItself ? Elsa3CollectionText.HoldsItself : Elsa3CollectionText.Read;
    }

    /// <summary>An object's properties with their names as written: null for a name written with an escape, which System.Text.Json did not match as metadata.</summary>
    private static List<(string? Name, JsonElement Value)> PropertiesAsWritten(JsonElement item)
    {
        var names = new List<string?>();
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(item.GetRawText()));
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            names.Add(reader.ValueIsEscaped ? null : reader.GetString());
            reader.Read();
            reader.Skip();
        }

        return names.Zip(item.EnumerateObject(), (name, property) => (name, property.Value)).ToList();
    }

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
            // Changed data is written with the baseline's relaxed encoder (docs/serialization.md).
            return IsTypeWrapper(node) || !Strip(node) ? null : node!.ToJsonString(JsonBaseline.Options);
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
