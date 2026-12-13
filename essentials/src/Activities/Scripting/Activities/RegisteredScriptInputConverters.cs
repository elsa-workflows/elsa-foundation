using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Serialization.Core;

namespace Elsa.Activities.Scripting.Activities;

internal sealed class RegisteredScriptTextConverter : JsonConverter<string>
{
    public override bool HandleNull => true;

    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.Null => string.Empty,
        JsonTokenType.String => reader.GetString()!,
        _ => throw new JsonConversionException("javascript.script.invalid", "RunJavaScript's script must be a string.")
    };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

internal sealed class RegisteredScriptArgumentsConverter : JsonConverter<JsonElement>
{
    public override bool HandleNull => true;

    public override JsonElement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        JsonElement.ParseValue(ref reader);

    public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, JsonBaseline.Options);
}

internal sealed class RegisteredScriptOutcomesConverter : JsonConverterFactory
{
    // Publication resolves the authored collection to List<string>; activation hydrates the declared property type.
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert == typeof(List<string>) || typeToConvert == typeof(ICollection<string>);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        typeToConvert == typeof(List<string>)
            ? new OutcomesConverter<List<string>>(static names => names.ToList())
            : new OutcomesConverter<ICollection<string>>(static names => names.ToArray());

    private sealed class OutcomesConverter<TCollection>(Func<IEnumerable<string>, TCollection> collect)
        : JsonConverter<TCollection> where TCollection : class, ICollection<string>
    {
        public override TCollection Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw Refused();
            return collect(document.RootElement.EnumerateArray().Select(value => value.ValueKind switch
            {
                JsonValueKind.String => value.GetString()!,
                JsonValueKind.Number => value.GetRawText(),
                _ => throw Refused()
            }));
        }

        public override void Write(Utf8JsonWriter writer, TCollection value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.ToArray(), options);
    }

    private static JsonConversionException Refused() =>
        new("javascript.outcomes.invalid", "RunJavaScript's possible outcomes must be a list of strings or numbers.");
}
