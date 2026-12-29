using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal static class RuntimeArtifactJson
{
    private static readonly JsonSerializerOptions Options = CreateOptions();
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Deserialize<T>(string value) => DeserializeCore<T>(value) ?? throw new InvalidDataException("The persisted Runtime JSON payload was empty.");
    // Inline storage makes a present JSON null unambiguous. Other storage forms retain their historical
    // nullable semantics; missing Inline payloads still reach the original constructor validation.
    private static T? DeserializeCore<T>(string value)
    {
        if (typeof(T) != typeof(DurableValueState)) return JsonSerializer.Deserialize<T>(value, Options);
        using var document = JsonDocument.Parse(value);
        var data = document.RootElement.Deserialize<DurableValueStateData>(Options)
            ?? throw new InvalidDataException("The persisted durable-value body was empty.");
        var inline = data.InlineValue;
        if (data.Storage == DurableValueStorage.Inline && !inline.HasValue)
        {
            // Match the selected serializer's exact current spelling and last-member semantics.
            JsonElement? member = null;
            foreach (var property in document.RootElement.EnumerateObject())
                if (property.NameEquals("inlineValue")) member = property.Value;
            if (member is { ValueKind: JsonValueKind.Null }) inline = member.Value.Clone();
        }
        return (T)(object)new DurableValueState(data.DurableValueId, data.WorkflowExecutionId, data.ValueId, data.Type,
            data.Lifecycle, data.Storage, inline, data.ExternalReference, data.SourceActivityExecutionId, data.CapturedAt, data.Metadata);
    }

    private sealed record DurableValueStateData(string DurableValueId, string WorkflowExecutionId, string ValueId,
        RuntimeValueTypeDescriptor Type, DurableValueLifecycle Lifecycle, DurableValueStorage Storage, JsonElement? InlineValue,
        DurableValueExternalReference? ExternalReference, string? SourceActivityExecutionId, DateTimeOffset CapturedAt,
        IReadOnlyDictionary<string, string> Metadata);

    private static JsonSerializerOptions CreateOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(WorkflowExecutable))
            {
                info.Properties.Remove(info.Properties.Single(x => x.Name.Equals(nameof(WorkflowExecutable.Nodes), StringComparison.OrdinalIgnoreCase)));
                info.Properties.Remove(info.Properties.Single(x => x.Name.Equals(nameof(WorkflowExecutable.NodesById), StringComparison.OrdinalIgnoreCase)));
            }
        });
        var options = new JsonSerializerOptions(Elsa.Serialization.Core.JsonBaseline.Options) { TypeInfoResolver = resolver };
        options.Converters.Add(new JsonStringEnumConverter());
        // Runtime artifact identities are opaque UTF-16 values. Encoding string values as framed UTF-16
        // preserves accepted lone surrogates in JSON before the payload reaches a provider.
        options.Converters.Add(new LosslessUtf16StringConverter());
        return options;
    }

    private sealed class LosslessUtf16StringConverter : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => Decode(ref reader);

        public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => Decode(ref reader);

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(EfRelationalIdentity.Encode(value));

        public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WritePropertyName(EfRelationalIdentity.Encode(value));

        private static string Decode(ref Utf8JsonReader reader) =>
            EfRelationalIdentity.Decode(reader.GetString() ?? throw new JsonException("A runtime artifact string was null."));
    }
}
