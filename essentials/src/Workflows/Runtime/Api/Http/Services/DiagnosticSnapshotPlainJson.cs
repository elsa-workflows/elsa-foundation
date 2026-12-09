using System.Text.Json;

namespace Elsa.Workflows.Runtime.Api.Services;

/// <summary>
/// Spec 1249 (provisional, replaced by the value-capture initiative's audited JSON read-back): turns a stored diagnostic
/// snapshot tree back into the JSON value it describes, when the tree is complete. A tree is complete when no node at
/// any depth marks a loss: a truncated node, a truncated string, object or array, a redacted, error or unsupported node,
/// or a node this reader does not know. A complete tree keeps number text, string text, member names and order, item
/// order and null exactly, so the plain value equals the value captured.
/// </summary>
internal static class DiagnosticSnapshotPlainJson
{
    /// <summary>Converts a complete tree; returns false, with no value, for an incomplete or malformed one.</summary>
    public static bool TryConvert(JsonElement tree, out JsonElement plain)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        // The JSON baseline's encoder (ADR 0091), so string text is escaped as the captured value was.
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = Elsa.Serialization.Core.JsonBaseline.Options.Encoder }))
        {
            if (!TryWrite(tree, writer))
            {
                plain = default;
                return false;
            }
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        plain = document.RootElement.Clone();
        return true;
    }

    private static bool TryWrite(JsonElement node, Utf8JsonWriter writer)
    {
        if (node.ValueKind != JsonValueKind.Object || !TryGetString(node, "kind", out var kind))
            return false;

        switch (kind)
        {
            case "null":
                writer.WriteNullValue();
                return true;

            case "scalar" when node.TryGetProperty("value", out var scalar) && scalar.ValueKind is JsonValueKind.True or JsonValueKind.False:
                writer.WriteBooleanValue(scalar.ValueKind == JsonValueKind.True);
                return true;

            case "number" when node.TryGetProperty("value", out var number) && number.ValueKind == JsonValueKind.Number:
                writer.WriteRawValue(number.GetRawText(), skipInputValidation: true);
                return true;

            case "string" when !IsTruncated(node) && TryGetString(node, "preview", out var text):
                writer.WriteStringValue(text);
                return true;

            case "object" when !IsTruncated(node) && node.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Array:
                writer.WriteStartObject();
                foreach (var property in properties.EnumerateArray())
                {
                    if (property.ValueKind != JsonValueKind.Object ||
                        !TryGetString(property, "name", out var name) ||
                        !property.TryGetProperty("value", out var value))
                        return false;
                    writer.WritePropertyName(name);
                    if (!TryWrite(value, writer))
                        return false;
                }
                writer.WriteEndObject();
                return true;

            case "array" when !IsTruncated(node) && node.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in items.EnumerateArray())
                {
                    if (!TryWrite(item, writer))
                        return false;
                }
                writer.WriteEndArray();
                return true;

            default:
                // truncated, redacted, error, unsupported, an unknown kind, or a known kind missing its value.
                return false;
        }
    }

    private static bool IsTruncated(JsonElement node) =>
        node.TryGetProperty("truncated", out var truncated) && truncated.ValueKind != JsonValueKind.False;

    private static bool TryGetString(JsonElement node, string name, out string value)
    {
        if (node.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString()!;
            return true;
        }

        value = "";
        return false;
    }
}
