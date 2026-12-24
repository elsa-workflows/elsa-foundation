extern alias ActivityContracts;

using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using ActivityContracts::Elsa.Activities;
using Elsa.Activities.Http.Models;
using Elsa.Activities.Http.Serialization;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.Http.Kernel;

/// <summary>Reads both retained historical responses and the registered response instruction.</summary>
internal static class HttpWorkflowResponse
{
    private static readonly JsonSerializerOptions Wire = new(HttpWorkflowRequest.WireOptions)
    {
        Converters = { new HttpHeaderValuesJsonConverter() }
    };

    internal const string WorkflowInstanceIdHeader = "x-elsa-workflow-instance-id";
    private const string TestRunReplyProtocol = "elsa.http.test-run.v1";
    private const string TextType = "text/plain; charset=utf-8";

    internal static HttpRequestReply Present(EventReply reply, bool admissionOnly = false)
    {
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (reply.RunId is { } runId) headers[WorkflowInstanceIdHeader] = [runId];
        if (reply is { Status: EventReplyStatus.Refused, RetryAfter: { } retry, Refusal: { } reason })
        {
            headers["Retry-After"] = [Math.Max(1, Math.Ceiling(retry.TotalSeconds)).ToString(CultureInfo.InvariantCulture)];
            return Text(reason == EventRefusal.RateLimited ? 429 : 503,
                reason == EventRefusal.Busy ? "NodeBusy" : reason.ToString());
        }

        return reply switch
        {
            { Status: EventReplyStatus.Replied, Item: { } item } when Read(item) is { } instruction => Designed(instruction),
            { Status: EventReplyStatus.Replied } => Text(500, "the workflow answered with something this edge cannot send"),
            { Status: EventReplyStatus.Accepted } => new(202, "text/plain", null, headers),
            { Status: EventReplyStatus.NoReceiver } => Text(404, "no workflow serves this route"),
            { Status: EventReplyStatus.TimedOut } => Text(408, "the workflow did not answer in time"),
            { Status: EventReplyStatus.HostLost } => Text(503, "the workflow's owner was lost"),
            { Status: EventReplyStatus.Ended, RunStatus: EventRunStatus.Faulted } => Text(500, "the workflow faulted"),
            { Status: EventReplyStatus.Ended, RunStatus: EventRunStatus.Cancelled } => Text(503, "The workflow was terminated before it answered."),
            { Status: EventReplyStatus.Ended } => new(204, "text/plain", null, headers),
            _ when admissionOnly => Text(503, "the workflow could not be started"),
            _ => Text(500, "the workflow answered with something this edge cannot send")
        };

        HttpRequestReply Text(int status, string message) => new(status, TextType, message, headers);

        HttpRequestReply Designed(HttpResponseInstruction instruction)
        {
            foreach (var (key, values) in instruction.Headers)
                if (!key.Equals(WorkflowInstanceIdHeader, StringComparison.OrdinalIgnoreCase))
                    headers[key] = values;
            var mediaType = !string.IsNullOrWhiteSpace(instruction.ContentType) ? instruction.ContentType
                : instruction.Body is { ValueKind: JsonValueKind.String } ? "text/plain" : "application/json";
            var body = instruction.Body switch
            {
                null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
                { ValueKind: JsonValueKind.String } text when mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) => text.GetString(),
                { } value => value.GetRawText()
            };
            return new(instruction.StatusCode, mediaType, body, headers);
        }
    }

    internal static WorkflowTestRunHeldReply CaptureTestRunReply(HttpRequestReply reply, bool ownerAccepted)
    {
        var retainedBytes = sizeof(char) *
            ((long)(reply.Body?.Length ?? 0) + reply.ContentType.Length + reply.Headers.Sum(field => (long)field.Key.Length + field.Value.Sum(value => (long)value.Length)));
        return new(TestRunReplyProtocol, JsonSerializer.SerializeToElement(reply), Math.Max(1, retainedBytes),
            timedOut: reply.StatusCode == 408, ownerAccepted: ownerAccepted);
    }

    internal static HttpRequestReply? ReadTestRunReply(WorkflowTestRunHeldReply? reply)
    {
        if (reply is not { Protocol: TestRunReplyProtocol } || reply.Payload.Deserialize<HttpRequestReply>() is not { } http)
            return null;

        return http with { Headers = http.Headers.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase) };
    }

    internal static HttpResponseInstruction? Read(JsonElement payload)
    {
        try
        {
            return payload.Deserialize<HttpResponseInstruction>(Wire) is
                { StatusCode: >= 100 and < 1000, Headers: not null } response ? response : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal sealed record HttpRequestReply(int StatusCode, string ContentType, string? Body, IReadOnlyDictionary<string, string[]> Headers);
