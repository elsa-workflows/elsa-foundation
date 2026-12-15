using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Http.Core;

namespace Elsa.Activities.Http.Serialization;

/// <summary>Reads an explicitly unset optional switch as the route's default.</summary>
internal sealed class HttpRouteSwitchConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType != JsonTokenType.Null && reader.GetBoolean();

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) =>
        writer.WriteBooleanValue(value);
}

/// <summary>Reads the published name or numeric form, retaining the synchronous default for an unset setting.</summary>
internal sealed class HttpRouteResponseModeConverter : JsonConverter<ResponseMode>
{
    public override ResponseMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return ResponseMode.Sync;
        if (reader.TokenType == JsonTokenType.String &&
            Enum.TryParse<ResponseMode>(reader.GetString(), ignoreCase: true, out var named) && Enum.IsDefined(named))
            return named;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) && Enum.IsDefined((ResponseMode)number))
            return (ResponseMode)number;
        throw new JsonException("Select a literal Sync or Async response mode.");
    }

    public override void Write(Utf8JsonWriter writer, ResponseMode value, JsonSerializerOptions options) =>
        writer.WriteNumberValue((int)value);
}
