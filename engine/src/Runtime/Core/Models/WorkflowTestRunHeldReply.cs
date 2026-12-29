using System.Text.Json;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>A bounded, in-process Test Run reply in a request module's wire format.</summary>
public sealed class WorkflowTestRunHeldReply
{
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
}
