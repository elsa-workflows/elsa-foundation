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

internal sealed class RegisteredScriptOutcomesConverter : JsonConverter<ICollection<string>>
{
    public override ICollection<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw Refused();
        return document.RootElement.EnumerateArray().Select(value => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.Number => value.GetRawText(),
            _ => throw Refused()
        }).ToArray();
    }

    public override void Write(Utf8JsonWriter writer, ICollection<string> value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value.ToArray(), options);

    private static JsonConversionException Refused() =>
        new("javascript.outcomes.invalid", "RunJavaScript's possible outcomes must be a list of strings or numbers.");
}
