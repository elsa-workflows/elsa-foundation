using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Engine.Model;

/// <summary>What a <see cref="Conversion"/> does to a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConversionKind>))]
internal enum ConversionKind
{
    /// <summary>A finite number becomes its shortest round-trip text, in the invariant culture.</summary>
    NumberToText,
    /// <summary>A list or an array is carried element by element; with <see cref="Conversion.NumericElements"/>, every element must be a number.</summary>
    Collection,
    /// <summary>A value becomes dynamic JSON: the same value, with every object's members in ordinal order.</summary>
    Canonical,
    /// <summary>JSON is read into <see cref="Conversion.Shape"/>: from text that holds it (<see cref="Conversion.Formatted"/>), or from a JSON value.</summary>
    Json,
    /// <summary>A value becomes the text of its JSON.</summary>
    JsonText,
    /// <summary>A number stays the number it is; any other value does not convert (numeric widening). With <see cref="Conversion.Scalar"/>, the number must be one that scalar holds.</summary>
    Number,
}

/// <summary>What a <see cref="ConversionKind.Json"/> conversion accepts.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<JsonShape>))]
internal enum JsonShape
{
    /// <summary>Any JSON value.</summary>
    Any,
    /// <summary>A JSON object only.</summary>
    Object,
    /// <summary>A JSON array only.</summary>
    Array,
    /// <summary>A JSON value whose kind is the scalar <see cref="Conversion.Scalar"/>'s. Text is never parsed into a boolean or a number.</summary>
    Scalar,
}

/// <summary>
/// A conversion publication pinned for an input binding or an output capture, with the limits it pinned. A value that is
/// null converts to null. A value that does not convert faults the activity that reads or captures it.
/// </summary>
internal sealed record Conversion(ConversionKind Kind)
{
    public bool NumericElements { get; init; }
    public bool Formatted { get; init; }
    public JsonShape Shape { get; init; }
    /// <summary>For <see cref="JsonShape.Scalar"/>, and for a <see cref="ConversionKind.Number"/> that checks its number: Boolean, String, or a number kind (Int32, Double, Decimal and so on).</summary>
    public string? Scalar { get; init; }
    public int MaxDepth { get; init; } = 64;
    public int MaxItems { get; init; } = 10_000;
    public long MaxBytes { get; init; } = 1_048_576;
}

/// <summary>An input whose value is converted after it is read (<see cref="Conversion"/>).</summary>
internal sealed record ConvertedBinding(Binding Source, Conversion Conversion) : Binding
{
    /// <summary>What of the input the value is, where it is not the input itself ("parameter 'amount'"); a fault names it.</summary>
    public string? Part { get; init; }
}

/// <summary>A value that a pinned conversion does not accept.</summary>
internal sealed class NativeConversionException(string message) : Exception(message);

/// <summary>
/// Applies pinned conversions to values, with the results and the refusals of the designer's run time (spec 1228).
/// One case differs. The designer's run time kept both members of an object that names one member twice. A value of
/// this host holds one member of a name and throws where a second is read, so a conversion whose result is a JSON
/// value refuses such an object, and the node faults there instead of failing later, outside any node. Neither spec
/// 1228 nor ADR 0091 speaks of repeated names. A conversion whose result is text keeps both members.
/// </summary>
internal static class Conversions
{
    /// <summary>The fault code of an input whose value did not convert.</summary>
    public const string InputFaultCode = "input.conversion.failed";

    /// <summary>The scalar kinds a <see cref="JsonShape.Scalar"/> conversion checks.</summary>
    public static readonly IReadOnlySet<string> Scalars = new HashSet<string>(StringComparer.Ordinal)
    {
        "Boolean", "String", "Byte", "SByte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Single", "Double", "Decimal",
    };

    // The designer's JSON baseline writes text with this encoder, so converted text reads the same on both hosts.
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The JSON text of a value, as the designer's baseline writes it.</summary>
    public static string Text(JsonNode? value)
    {
        if (value is null) return "null";
        // Written through a writer of its own, whose depth (1000) is past any limit a plan pins in practice; the
        // serializer's options would stop at 64.
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = WriterDepth }))
            value.WriteTo(writer, Relaxed);
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private const int WriterDepth = 1000;

    /// <summary>The deepest value a plan may pin on this host: every conversion walks a value level by level, on the stack.</summary>
    public const int MaxPinnedDepth = 256;

    /// <exception cref="NativeConversionException">The value does not convert.</exception>
    public static JsonNode? Apply(Conversion conversion, JsonNode? value)
    {
        if (value is null) return null;
        string text;
        try { text = Text(value); }
        catch (InvalidOperationException) { throw new NativeConversionException($"the value is nested deeper than the {WriterDepth} levels this host writes, or holds text that is not valid Unicode"); }
        // A number JSON has no text for (NaN, an infinity). No text is known to end here: a lone surrogate in a string
        // value is written as the replacement character. The message names text too, should the writer refuse one.
        catch (ArgumentException) { throw new NativeConversionException("the value holds a number (NaN or an infinity) or text (not valid Unicode) that JSON does not write"); }
        if (Encoding.UTF8.GetByteCount(text) > conversion.MaxBytes)
            throw new NativeConversionException($"maximum payload size '{conversion.MaxBytes}' bytes was exceeded");
        // The value is read as a document, as the designer's run time read it. Reading it never throws on an object
        // that names one member twice, where a JSON object node throws on the second.
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = WriterDepth });
        var root = document.RootElement;
        try
        {
            return conversion.Kind switch
            {
                ConversionKind.Number => Number(conversion, root, text),
                ConversionKind.NumberToText => NumberToText(root),
                ConversionKind.Collection => Collection(conversion, root, text),
                ConversionKind.Canonical => Canonical(conversion, root),
                ConversionKind.Json => Json(conversion, root),
                ConversionKind.JsonText => JsonText(conversion, root, text),
                _ => throw new NativeConversionException($"the pinned operation '{conversion.Kind}' is unsupported"),
            };
        }
        // Formatted content can escape text that is no Unicode (a lone surrogate), which has no name or text to write.
        catch (InvalidOperationException) { throw new NativeConversionException("malformed JSON content: text that is not valid Unicode"); }
    }

    // The converted value, as a node of its own. An object in it that names one member twice is refused here (see the class).
    private static JsonNode? Node(string text)
    {
        using (var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = WriterDepth }))
            RefuseRepeatedNames(document.RootElement);
        return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = WriterDepth });
    }

    private static void RefuseRepeatedNames(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in value.EnumerateObject())
                {
                    if (!names.Add(member.Name))
                        throw new NativeConversionException($"an object names member '{member.Name}' twice, which a value on this host does not hold");
                    RefuseRepeatedNames(member.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray()) RefuseRepeatedNames(item);
                break;
            case JsonValueKind.String:
                // Text that is no Unicode (an escaped lone surrogate) throws here, where the node faults, not where it is next read.
                _ = value.GetString();
                break;
        }
    }

    private static JsonNode? Number(Conversion conversion, JsonElement value, string text)
    {
        if (value.ValueKind != JsonValueKind.Number)
            throw new NativeConversionException("numeric widening requires a JSON number source value");
        // With a scalar named, the number must be one that scalar holds (an expression's result, read as its source type).
        if (conversion.Scalar is not null) RequireScalar(conversion, value);
        return Node(text);
    }

    private static JsonNode NumberToText(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number))
            throw new NativeConversionException("numeric text formatting requires a finite Double");
        return JsonValue.Create(number.ToString("R", CultureInfo.InvariantCulture));
    }

    private static JsonNode? Collection(Conversion conversion, JsonElement value, string text)
    {
        if (value.ValueKind != JsonValueKind.Array)
            throw new NativeConversionException("recursive collection conversion requires a JSON array source value");
        if (value.GetArrayLength() > conversion.MaxItems)
            throw new NativeConversionException($"maximum collection size '{conversion.MaxItems}' was exceeded");
        if (conversion.NumericElements && value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.Number))
            throw new NativeConversionException("recursive numeric widening requires every collection element to be a JSON number");
        return Node(text);
    }

    private static JsonNode? Canonical(Conversion conversion, JsonElement value)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = WriterDepth }))
            WriteCanonical(conversion, value, writer, 1);
        return Node(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    private static void WriteCanonical(Conversion conversion, JsonElement value, Utf8JsonWriter writer, int depth)
    {
        if (depth > conversion.MaxDepth)
            throw new NativeConversionException($"maximum conversion depth '{conversion.MaxDepth}' was exceeded");
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var members = value.EnumerateObject().OrderBy(member => member.Name, StringComparer.Ordinal).ToArray();
                if (members.Length > conversion.MaxItems)
                    throw new NativeConversionException($"maximum collection size '{conversion.MaxItems}' was exceeded");
                writer.WriteStartObject();
                foreach (var member in members)
                {
                    writer.WritePropertyName(member.Name);
                    WriteCanonical(conversion, member.Value, writer, depth + 1);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                if (value.GetArrayLength() > conversion.MaxItems)
                    throw new NativeConversionException($"maximum collection size '{conversion.MaxItems}' was exceeded");
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) WriteCanonical(conversion, item, writer, depth + 1);
                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static JsonNode? Json(Conversion conversion, JsonElement value)
    {
        JsonDocument? parsed = null;
        try
        {
            var root = value;
            if (conversion.Formatted && value.ValueKind == JsonValueKind.String)
            {
                var content = value.GetString()!;
                if (Encoding.UTF8.GetByteCount(content) > conversion.MaxBytes)
                    throw new NativeConversionException($"maximum payload size '{conversion.MaxBytes}' bytes was exceeded");
                try { root = (parsed = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = conversion.MaxDepth })).RootElement; }
                catch (JsonException malformed) { throw new NativeConversionException($"malformed JSON content: {malformed.Message}"); }
            }
            if (Count(conversion, root, 1) > conversion.MaxItems)
                throw new NativeConversionException($"maximum JSON node count '{conversion.MaxItems}' was exceeded");
            switch (conversion.Shape)
            {
                // Content that holds null is a null value: the input's own rule accepts or refuses it (spec 1228 FR-021b).
                case not JsonShape.Any when root.ValueKind == JsonValueKind.Null:
                    return null;
                case JsonShape.Object when root.ValueKind != JsonValueKind.Object:
                    throw new NativeConversionException($"{Describe(root.ValueKind)} is not a JSON object");
                case JsonShape.Array when root.ValueKind != JsonValueKind.Array:
                    throw new NativeConversionException($"{Describe(root.ValueKind)} is not a JSON array");
                case not JsonShape.Scalar:
                    return Canonical(conversion, root);
                default:
                    RequireScalar(conversion, root);
                    return Node(root.GetRawText());
            }
        }
        finally { parsed?.Dispose(); }
    }

    // What the designer's typed read accepts for a scalar, with strict number handling: the JSON kind must be the
    // target's, and a number must be one the target holds.
    private static void RequireScalar(Conversion conversion, JsonElement element)
    {
        var kind = conversion.Scalar ?? "";
        var fits = kind switch
        {
            "Boolean" => element.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "String" => element.ValueKind == JsonValueKind.String,
            _ when element.ValueKind != JsonValueKind.Number => false,
            "Byte" => element.TryGetByte(out _),
            "SByte" => element.TryGetSByte(out _),
            "Int16" => element.TryGetInt16(out _),
            "UInt16" => element.TryGetUInt16(out _),
            "Int32" => element.TryGetInt32(out _),
            "UInt32" => element.TryGetUInt32(out _),
            "Int64" => element.TryGetInt64(out _),
            "UInt64" => element.TryGetUInt64(out _),
            "Single" => element.TryGetSingle(out _),
            "Double" => element.TryGetDouble(out _),
            "Decimal" => element.TryGetDecimal(out _),
            _ => false,
        };
        if (!fits)
            throw new NativeConversionException($"typed JSON conversion failed at '$': {Describe(element.ValueKind)}{(element.ValueKind == JsonValueKind.Number ? " of that value" : "")} is not a {kind}");
    }

    private static string Describe(JsonValueKind kind) => kind switch
    {
        JsonValueKind.True or JsonValueKind.False => "a JSON boolean",
        JsonValueKind.Number => "a JSON number",
        JsonValueKind.String => "a JSON string",
        JsonValueKind.Array => "a JSON array",
        JsonValueKind.Object => "a JSON object",
        _ => "null",
    };

    private static JsonNode JsonText(Conversion conversion, JsonElement value, string text)
    {
        if (Count(conversion, value, 1) > conversion.MaxItems)
            throw new NativeConversionException($"maximum JSON node count '{conversion.MaxItems}' was exceeded");
        return JsonValue.Create(text);
    }

    private static int Count(Conversion conversion, JsonElement value, int depth)
    {
        if (depth > conversion.MaxDepth)
            throw new NativeConversionException($"maximum conversion depth '{conversion.MaxDepth}' was exceeded");
        return value.ValueKind switch
        {
            JsonValueKind.Object => 1 + value.EnumerateObject().Sum(member => Count(conversion, member.Value, depth + 1)),
            JsonValueKind.Array => 1 + value.EnumerateArray().Sum(item => Count(conversion, item, depth + 1)),
            _ => 1,
        };
    }
}
