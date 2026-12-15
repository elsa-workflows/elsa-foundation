using System.Text.Json.Serialization;

namespace Kernel.Native;

internal sealed record RegisteredWaitReceipt(string Prefix, string EventId);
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

    private async ValueTask<bool> ExceedsTrackedWaitLimitAfterAcknowledgmentsAsync(IReadOnlyList<Trigger>? triggers)
    {
        if (_s.RegisteredWaitReceipts is not { Count: > 0 } receipts || turn.Tenant is not { } tenant ||
            options.ReadAcknowledgedRegisteredWaits is not { } read)
            return true;
        var acknowledged = await read(tenant, turn.Actor, receipts.ToDictionary(pair => pair.Key, pair => pair.Value.EventId),
            cancellationToken);
        foreach (var waitId in acknowledged) receipts.Remove(waitId);
        if (receipts.Count == 0) _s.RegisteredWaitReceipts = null;
        return ExceedsTrackedWaitLimit(triggers);
    }

    private void KeepWaitReceipt(Frame frame, string id, WaitEntry wait, string? eventId)
    {
        if (wait.Kind == "event" && (frame.RecoveryInputs ?? frame.RegisteredWaitInputs) is not null)
            frame.RegisteredWorkPublicWaitId = id;
        if (!wait.TracksResumption || string.IsNullOrEmpty(eventId)) return;
        (_s.RegisteredWaitReceipts ??= new(StringComparer.Ordinal)).Add(id, new(Prefix(wait.Key), eventId));
    }

    private static string Prefix(string key) => key[..(key.IndexOf(':') + 1)];
}
