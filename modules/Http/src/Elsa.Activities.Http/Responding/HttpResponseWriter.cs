using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Elsa.Http.Core.Content;
using Microsoft.AspNetCore.Http;

namespace Elsa.Activities.Http.Responding;

/// <summary>Writes the response that a workflow committed.</summary>
internal static class HttpResponseWriter
{
    private static readonly JsonWriterOptions BodyWriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static async ValueTask WriteAsync(
        HttpResponse response,
        HttpResponseInstruction instruction,
        string workflowExecutionId,
        IEnumerable<IHttpContentFactory> contentFactories,
        CancellationToken cancellationToken)
    {
        response.StatusCode = instruction.StatusCode;

        foreach (var (name, values) in instruction.Headers)
            response.Headers[name] = values;

        response.Headers[HttpWorkflowResponse.WorkflowInstanceIdHeader] = workflowExecutionId;
        var body = BodyText(instruction.Body);
        var contentType = string.IsNullOrWhiteSpace(instruction.ContentType)
            ? InferContentType(instruction.Body)
            : instruction.ContentType;

        if (string.IsNullOrEmpty(body) || instruction.StatusCode == StatusCodes.Status204NoContent)
        {
            if (!string.IsNullOrWhiteSpace(instruction.ContentType))
                response.ContentType = instruction.ContentType;
            return;
        }

        var factory = MatchContentFactory(contentFactories, contentType);
        if (factory is not null)
        {
            using var content = factory.CreateHttpContent(body, contentType);
            if (content.Headers.ContentType is { } factoryContentType)
                response.ContentType = factoryContentType.ToString();
            await content.CopyToAsync(response.Body, cancellationToken);
            return;
        }

        response.ContentType = contentType;
        await response.WriteAsync(body, cancellationToken);
    }

    /// <summary>
    /// The text to send: a JSON string as its text, any other value as compact JSON with its keys and characters as the
    /// workflow produced them. A JSON null is no body.
    /// </summary>
    internal static string? BodyText(JsonElement? body) => body switch
    {
        null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { } value => CompactJson(value)
    };

    private static string CompactJson(JsonElement value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, BodyWriterOptions))
            value.WriteTo(writer);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Elsa 3's inference for an unset content type: text is <c>text/plain</c>, any other value JSON.</summary>
    internal static string InferContentType(JsonElement? body) =>
        body is { ValueKind: JsonValueKind.String } ? "text/plain" : "application/json";

    private static IHttpContentFactory? MatchContentFactory(IEnumerable<IHttpContentFactory> contentFactories, string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return null;

        var mediaType = contentType.Split(';', 2)[0].Trim();
        return contentFactories.FirstOrDefault(factory => factory.SupportedContentTypes
            .Any(supported => string.Equals(supported, mediaType, StringComparison.OrdinalIgnoreCase)));
    }
}
