using System.Text.Json.Serialization;

namespace Elsa.Workflows.Engine.Model;

internal sealed record RegisteredWaitReceipt(string Prefix, string EventId);
internal sealed partial class NativeState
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
        var tracked = triggers.Select(wait => wait switch
        {
            KeyTrigger { TracksResumption: true } key => Prefix(key.Key),
            RegisteredWorkTrigger work => work.OpeningWaitPrefix,
            _ => null
        }).OfType<string>();
        foreach (var group in tracked.GroupBy(prefix => prefix))
        {
            var live = _s.Waits.Values.Count(wait =>
                (wait.OpeningWaitPrefix ?? (wait.TracksResumption ? Prefix(wait.Key) : null)) == group.Key);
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
        var publicWaitId = wait.PublicWaitId ?? id;
        if (wait.Kind == "event" && (frame.RecoveryInputs ?? frame.RegisteredWaitInputs) is not null)
            frame.RegisteredWorkPublicWaitId = publicWaitId;
        if (!wait.TracksResumption || string.IsNullOrEmpty(eventId)) return;
        (_s.RegisteredWaitReceipts ??= new(StringComparer.Ordinal)).Add(publicWaitId, new(Prefix(wait.Key), eventId));
    }

    private static string Prefix(string key) => key[..(key.IndexOf(':') + 1)];
}
