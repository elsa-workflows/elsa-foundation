using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Persistence.PostgreSql;

/// <summary>A live reply as UTF-8 JSON. It refuses one that is larger than a receiver accepts, before it takes the memory.</summary>
internal static class ReplyContent
{
    internal const int MaxBytes = 16 * 1024 * 1024;
    private const int WireDepth = 64;
    private const int StringSegment = 4_096;

    private static readonly JsonSerializerOptions WriterOptions = new()
    {
        MaxDepth = WireDepth,
        Converters = { new SegmentedString(), new SegmentedNode() }
    };
    private static readonly JsonSerializerOptions ReaderOptions = new() { MaxDepth = WireDepth };

    private enum ItemKind { Json, Text, Boolean, Creation }
    private sealed record WireReply(Reply Reply, ItemKind Item);

    internal static ReadOnlySpan<byte> Write(Reply reply)
    {
        var kind = reply.Item switch
        {
            string => ItemKind.Text,
            bool => ItemKind.Boolean,
            CreationResult => ItemKind.Creation,
            _ => ItemKind.Json
        };
        var buffer = new ReplyBuffer();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { MaxDepth = WireDepth }))
            JsonSerializer.Serialize(writer, new WireReply(reply, kind), WriterOptions);
        return buffer.Written;
    }

    internal static Reply? Read(ReadOnlySpan<byte> bytes)
    {
        var wire = JsonSerializer.Deserialize<WireReply>(bytes, ReaderOptions);
        if (wire?.Reply is not { } reply || reply.Item is not JsonElement value)
            return wire?.Reply;
        return reply with
        {
            Item = wire.Item switch
            {
                ItemKind.Text => value.GetString(),
                ItemKind.Boolean => value.GetBoolean(),
                ItemKind.Creation => value.Deserialize<CreationResult>(),
                _ => JsonNode.Parse(value.GetRawText())
            }
        };
    }

    private static InvalidDataException TooLarge() =>
        new("The live reply exceeds the receiver's message size limit.");

    private static void WriteString(Utf8JsonWriter writer, string value)
    {
        var remaining = value.AsSpan();
        while (remaining.Length > StringSegment)
        {
            writer.WriteStringValueSegment(remaining[..StringSegment], isFinalSegment: false);
            writer.Flush();
            remaining = remaining[StringSegment..];
        }
        writer.WriteStringValueSegment(remaining, isFinalSegment: true);
    }

    private static void WriteName(Utf8JsonWriter writer, string name)
    {
        if (name.Length <= StringSegment)
        {
            writer.WritePropertyName(name);
            return;
        }

        var space = MaxBytes - writer.BytesCommitted - writer.BytesPending - 4;
        if (name.Length > space) throw TooLarge();
        // Charge the exact escaped size before encoding a large name, so the writer can reserve its UTF-8 bytes directly.
        Span<char> escaped = stackalloc char[6 * StringSegment];
        var rest = name.AsSpan();
        while (!rest.IsEmpty)
        {
            var count = Math.Min(StringSegment, rest.Length);
            if (count < rest.Length && char.IsHighSurrogate(rest[count - 1])) count--;
            var encoded = JavaScriptEncoder.Default.Encode(rest[..count], escaped, out var consumed, out var written, isFinalBlock: true);
            if (encoded != OperationStatus.Done || (space -= written) < 0) throw TooLarge();
            rest = rest[consumed..];
        }
        writer.WritePropertyName(JsonEncodedText.Encode(name));
    }

    private sealed class SegmentedString : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => WriteString(writer, value);

        public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => WriteName(writer, value);
    }

    private sealed class SegmentedNode : JsonConverter<JsonNode>
    {
        public override bool CanConvert(Type type) => typeof(JsonNode).IsAssignableFrom(type);
        public override JsonNode Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, JsonNode value, JsonSerializerOptions options)
        {
            switch (value)
            {
                case JsonObject properties:
                    writer.WriteStartObject();
                    foreach (var (name, item) in properties)
                    {
                        WriteName(writer, name);
                        WriteItem(item);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonArray items:
                    writer.WriteStartArray();
                    foreach (var item in items) WriteItem(item);
                    writer.WriteEndArray();
                    break;
                case JsonValue scalar when scalar.TryGetValue<JsonElement>(out var element):
                    var raw = JsonMarshal.GetRawUtf8Value(element);
                    if (raw.Length > MaxBytes) throw TooLarge();
                    writer.WriteRawValue(raw, skipInputValidation: true);
                    break;
                case JsonValue scalar when scalar.TryGetValue<string>(out var text):
                    WriteString(writer, text);
                    break;
                default:
                    value.WriteTo(writer, options);
                    break;
            }

            void WriteItem(JsonNode? item)
            {
                if (item is null) writer.WriteNullValue();
                else Write(writer, item, options);
            }
        }
    }

    private sealed class ReplyBuffer : IBufferWriter<byte>
    {
        // A writer may reserve space for one escaped segment or padding beyond the bytes it advances.
        private const int CapacityLimit = MaxBytes + 18 * StringSegment + 256;
        private byte[] _buffer = [];
        private int _length;
        internal ReadOnlySpan<byte> Written => _buffer.AsSpan(0, _length);

        public void Advance(int count)
        {
            if (count < 0 || count > _buffer.Length - _length) throw new ArgumentOutOfRangeException(nameof(count));
            if (count > MaxBytes - _length) throw TooLarge();
            _length += count;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
            var required = (long)_length + Math.Max(sizeHint, 1);
            if (required > CapacityLimit) throw TooLarge();
            if (required > _buffer.Length)
                Array.Resize(ref _buffer, (int)Math.Min(CapacityLimit, Math.Max(required, Math.Max(256L, 2L * _buffer.Length))));
            return _buffer.AsMemory(_length);
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
    }
}
