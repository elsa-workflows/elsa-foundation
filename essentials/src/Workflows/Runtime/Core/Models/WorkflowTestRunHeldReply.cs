using System.Collections.Frozen;
using System.Text.Json;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>A bounded, in-process Test Run reply in a request module's wire format.</summary>
public sealed class WorkflowTestRunHeldReply
{
    private const string HttpProtocol = "elsa.http.test-run.v1";

    public WorkflowTestRunHeldReply(string protocol, JsonElement payload, long retainedBytes, bool timedOut = false, bool ownerAccepted = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protocol);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(retainedBytes);
        if (payload.ValueKind == JsonValueKind.Undefined)
            throw new ArgumentException("The reply must carry a defined payload.", nameof(payload));

        Protocol = protocol;
        Payload = payload.Clone();
        RetainedBytes = retainedBytes;
        TimedOut = timedOut;
        OwnerAccepted = ownerAccepted;
    }

    public string Protocol { get; }
    public JsonElement Payload { get; }
    public long RetainedBytes { get; }
    public bool TimedOut { get; }
    public bool OwnerAccepted { get; }

    /// <summary>Adapts the released HTTP reply view to the module-neutral carrier.</summary>
    public static WorkflowTestRunHeldReply FromHttpReply(WorkflowTestRunHttpReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var retainedBytes = sizeof(char) *
            ((long)(reply.Body?.Length ?? 0) + reply.ContentType.Length + reply.Headers.Sum(field => (long)field.Key.Length + field.Value.Length));
        return new(HttpProtocol, JsonSerializer.SerializeToElement(reply), Math.Max(1, retainedBytes),
            timedOut: reply.StatusCode == 408, ownerAccepted: reply.OwnerAccepted);
    }

    internal WorkflowTestRunHttpReply? ReadHttpReply()
    {
        if (Protocol != HttpProtocol || Payload.Deserialize<WorkflowTestRunHttpReply>() is not { } http)
            return null;

        return http with
        {
            OwnerAccepted = OwnerAccepted,
            Headers = http.Headers.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)
        };
    }
}
