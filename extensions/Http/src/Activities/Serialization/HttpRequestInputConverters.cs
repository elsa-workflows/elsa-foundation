using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Activities.Http.Activities;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Activities.Http.Serialization;

/// <summary>An input of <see cref="SendHttpRequest"/> that names no request this host sends.</summary>
internal sealed class HttpInputException(string input, string message) : JsonException(Describe(input, message)), IRuntimeFaultClassification
{
    internal const string Code = "http.request.invalid";

    public bool IsRetryable => false;
    public string FailureCode => Code;

    internal static string Describe(string input, string message) => $"The HTTP input '{input}' is invalid. {message}";
}

/// <summary>Reads an absolute HTTP or HTTPS address.</summary>
internal sealed class HttpAddressJsonConverter : JsonConverter<Uri>
{
    public override Uri Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = JsonNode.Parse(ref reader) is JsonValue value && value.TryGetValue<string>(out var read) ? read : null;
        return Uri.TryCreate(text, UriKind.Absolute, out var address) && address.Scheme is "http" or "https"
            ? address
            : throw new HttpInputException(nameof(SendHttpRequest.Url), "Use an absolute HTTP or HTTPS URL.");
    }

    public override void Write(Utf8JsonWriter writer, Uri value, JsonSerializerOptions options) => writer.WriteStringValue(value.OriginalString);
}

/// <summary>Reads text as it is, and any other value as its JSON text.</summary>
internal sealed class HttpBodyTextJsonConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return reader.GetString();
        using var value = JsonDocument.ParseValue(ref reader);
        return value.RootElement.GetRawText();
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

/// <summary>Reads one HTTP status code or a list of them, each a number or its text.</summary>
internal sealed class HttpStatusCodesJsonConverter : JsonConverter<ICollection<int>>
{
    public override ICollection<int> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        return root.ValueKind == JsonValueKind.Array ? [.. root.EnumerateArray().Select(ReadCode)] : [ReadCode(root)];
    }

    private static int ReadCode(JsonElement value) =>
        int.TryParse(value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText(), NumberStyles.None,
            CultureInfo.InvariantCulture, out var code) && code is >= 100 and <= 599
            ? code
            : throw new HttpInputException(nameof(SendHttpRequest.ExpectedStatusCodes), "Use HTTP status codes between 100 and 599.");

    public override void Write(Utf8JsonWriter writer, ICollection<int> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var code in value) writer.WriteNumberValue(code);
        writer.WriteEndArray();
    }
}

/// <summary>Reads a timeout the way the host reads the job's own deadline.</summary>
internal sealed class HttpTimeoutJsonConverter : JsonConverter<TimeSpan>
{
    public override TimeSpan Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        BoundedTimeout.TryParse(JsonNode.Parse(ref reader), BoundedTimeout.OneDay, out var timeout) && timeout is { } read
            ? read
            : throw new HttpInputException(nameof(SendHttpRequest.Timeout), "Use milliseconds or a time span of at most a day.");

    public override void Write(Utf8JsonWriter writer, TimeSpan value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("c", CultureInfo.InvariantCulture));
}
