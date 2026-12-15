extern alias ActivityContracts;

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
    private const string TextType = "text/plain; charset=utf-8";

    internal static WorkflowTestRunHttpReply Present(EventReply reply, bool admissionOnly = false)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (reply.RunId is { } runId) headers[WorkflowInstanceIdHeader] = runId;
        if (reply is { Status: EventReplyStatus.Refused, RetryAfter: { } retry, Refusal: { } reason })
        {
            headers["Retry-After"] = Math.Max(1, Math.Ceiling(retry.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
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

        WorkflowTestRunHttpReply Text(int status, string message) => new(status, TextType, message, headers);

        WorkflowTestRunHttpReply Designed(HttpResponseInstruction instruction)
        {
            foreach (var (key, values) in instruction.Headers)
                if (!key.Equals(WorkflowInstanceIdHeader, StringComparison.OrdinalIgnoreCase))
                    headers[key] = string.Join(", ", values);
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
