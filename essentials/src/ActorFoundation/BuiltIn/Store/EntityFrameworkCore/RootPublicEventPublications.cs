using Kernel.Foundation.Hosting;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal static partial class RootPublicEventPublications
{
    internal sealed record StoredPublication(string Incarnation, string EventId, int Status);

    internal static Contract.Admission? Validate(string key, string id, string? payload, Contract.AddOptions? add)
    {
        if (id.StartsWith('~') || id.Length == 0 || !FoundationMetadataLimits.FitsName(id))
            return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.InvalidEventId);
        return key.Length == 0 || !FoundationMetadataLimits.FitsLiveWaitName(key) ||
            !FoundationMetadataLimits.FitsRetainedEventPayload(payload) ||
            add?.DueAt is not null || add?.KeepFor < TimeSpan.Zero
                ? new(Contract.AdmissionOutcome.Refused) : null;
    }

    internal static async Task<Contract.PublicationReceipt?> ReadReplayAsync(KernelDb db, string tenant, string key, string id, string operation, long now, CancellationToken token)
    {
        var replay = await PublicationStatements.For(db).ReadReplayAsync(db, tenant, key, operation, now, token);
        if (replay is null) return null;
        if (DurableKeyJson.Read<string>(replay.EventId) != id)
            throw new StoreFormatException("The public event receipt operation differs from its admitted identity.");
        return Enum.IsDefined((Contract.PublicationStatus)replay.Status)
            ? new(key[(tenant.Length + 1)..], id, Guid.ParseExact(replay.Incarnation, "N"), (Contract.PublicationStatus)replay.Status)
            : throw new StoreFormatException("The public Event receipt has no qualified publication status.");
    }

    internal static async Task InsertAsync(KernelDb db, string tenant, string key, string id, string operation, Guid incarnation, string occurrence,
        string? payload, long now, long? receiveThrough, long? keepThrough,
        CancellationToken token)
    {
        var statements = PublicationStatements.For(db);
        if (receiveThrough is not null)
            await statements.ClearReceiptsAsync(db, tenant, key, operation, token);
        var (text, escaped) = RootAdmissionWire.EncodePayload(keepThrough is not null ? payload : null);
        if (await statements.InsertAsync(db, tenant, key, id, operation, incarnation, occurrence, text, escaped, now, receiveThrough,
                keepThrough, token) != 1)
            throw new StoreFormatException("The public event receipt was not stored.");
    }

    // The database clock may move backward after cleanup. New registrations take a stable tenant watermark,
    // while a previously covered publication retains its registration's original threshold.
    internal static async Task<long> RetentionThresholdAsync(KernelDb db, string tenant, long now, CancellationToken token)
    {
        var statements = PublicationStatements.For(db);
        await statements.EnsureHorizonAsync(db, tenant, token);
        var recorded = (await statements.ReadHorizonAsync(db, tenant, token)).Single();
        return Math.Max(now, checked(recorded + 1));
    }

    private static async Task AdvanceRetentionAsync(KernelDb db, string tenant, long sweptThrough,
        CancellationToken token)
    {
        var rows = await PublicationStatements.For(db).AdvanceHorizonAsync(db, tenant, sweptThrough, token);
        if (rows != 1) throw new StoreFormatException("The public event rows changed under the key lock during cleanup.");
    }
}
