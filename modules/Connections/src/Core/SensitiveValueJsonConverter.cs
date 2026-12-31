using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Connections.Core;

/// <summary>Refuses to serialize or deserialize a <see cref="SensitiveValue"/>.</summary>
public sealed class SensitiveValueJsonConverter : JsonConverter<SensitiveValue>
{
    public override SensitiveValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("SensitiveValue cannot be serialized or deserialized.");

    public override void Write(Utf8JsonWriter writer, SensitiveValue value, JsonSerializerOptions options) =>
        throw new NotSupportedException("SensitiveValue cannot be serialized or deserialized.");
}
