using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Elsa.Cli.Worker;

/// <summary>Serialization for the two private CLI messages that run inside the inspected host's closure.</summary>
internal static class WorkerJson
{
    internal static JsonSerializerOptions Create(JsonUnmappedMemberHandling unmappedMembers = JsonUnmappedMemberHandling.Skip)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            NumberHandling = JsonNumberHandling.Strict,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = unmappedMembers,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };
        options.Converters.Add(new CarriedJsonElementConverter());
        return options;
    }

    private sealed class CarriedJsonElementConverter : JsonConverter<JsonElement>
    {
        public override JsonElement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonElement.ParseValue(ref reader);

        public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options)
        {
            var serializerLimit = options.MaxDepth == 0 ? 64 : options.MaxDepth;
            var writerLimit = writer.Options.MaxDepth == 0 ? 1000 : writer.Options.MaxDepth;
            var limit = Math.Min(serializerLimit, writerLimit);
            var enclosingDepth = writer.CurrentDepth;
            // A raw write does not count the carried containers against the enclosing writer's depth.
            ValidateDepth(value, limit - enclosingDepth, limit, enclosingDepth);
            writer.WriteRawValue(value.GetRawText(), skipInputValidation: true);
        }

        private static void ValidateDepth(JsonElement value, int remaining, int limit, int enclosingDepth)
        {
            if (value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return;
            if (remaining < 1) throw new JsonConversionException(limit, enclosingDepth);

            if (value.ValueKind == JsonValueKind.Object)
                foreach (var property in value.EnumerateObject())
                    ValidateDepth(property.Value, remaining - 1, limit, enclosingDepth);
            else
                foreach (var element in value.EnumerateArray())
                    ValidateDepth(element, remaining - 1, limit, enclosingDepth);
        }
    }

    // WorkerRunner includes the exception type name in its existing failure message.
    private sealed class JsonConversionException(int limit, int enclosingDepth) : JsonException(
        $"json-depth-exceeded: The JSON value exceeds the maximum depth of {limit} when written at depth {enclosingDepth}.",
        "$", null, null);
}
