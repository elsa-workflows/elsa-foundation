using System.Text.Json;
using System.Text.Json.Serialization;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native;

internal sealed record RegisteredWaitReceipt(string Prefix, string EventId);
internal sealed record RegisteredWaitAcknowledgment(string WaitId, string EventId)
{
    internal const string Kind = "native.wait.acknowledge";
}

public sealed partial class NativeState
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Dictionary<string, RegisteredWaitReceipt>? RegisteredWaitReceipts { get; set; }
}

internal sealed partial class Burst
{
    private const int OutstandingRegisteredWaitLimit = 64;

    private bool ExceedsTrackedWaitLimit(IReadOnlyList<Trigger>? triggers)
    {
        if (triggers is null) return false;
        foreach (var group in triggers.OfType<KeyTrigger>().Where(wait => wait.TracksResumption).GroupBy(wait => Prefix(wait.Key)))
        {
            var live = _s.Waits.Values.Count(wait => wait.TracksResumption && Prefix(wait.Key) == group.Key);
            var resumed = _s.RegisteredWaitReceipts?.Values.Count(wait => wait.Prefix == group.Key) ?? 0;
            if (live + resumed + group.Count() > OutstandingRegisteredWaitLimit) return true;
        }
        return false;
    }

    private void KeepWaitReceipt(Frame frame, string id, WaitEntry wait, string? eventId)
    {
        if (wait.Kind == "event" && (frame.RecoveryInputs ?? frame.RegisteredWaitInputs) is not null)
            frame.RegisteredWorkPublicWaitId = id;
        if (!wait.TracksResumption || string.IsNullOrEmpty(eventId)) return;
        (_s.RegisteredWaitReceipts ??= new(StringComparer.Ordinal)).Add(id, new(Prefix(wait.Key), eventId));
    }

    private void AcknowledgeRegisteredWait(Contract.Message message)
    {
        try
        {
            if (message.Payload is { } payload &&
                JsonSerializer.Deserialize<RegisteredWaitAcknowledgment>(payload) is { WaitId.Length: > 0, EventId.Length: > 0 } acknowledgment &&
                _s.RegisteredWaitReceipts is { } receipts &&
                receipts.TryGetValue(acknowledgment.WaitId, out var saved) && saved.EventId == acknowledgment.EventId)
            {
                receipts.Remove(acknowledgment.WaitId);
                if (receipts.Count == 0) _s.RegisteredWaitReceipts = null;
            }
        }
        catch (JsonException)
        {
            turn.Reply(message, false);
            return;
        }
        turn.Reply(message, true);
    }

    private static string Prefix(string key) => key[..(key.IndexOf(':') + 1)];
}
