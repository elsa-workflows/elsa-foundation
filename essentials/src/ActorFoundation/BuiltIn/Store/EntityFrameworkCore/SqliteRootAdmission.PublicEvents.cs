using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal sealed partial class SqliteRootAdmission
{
    internal async Task<bool> MaintainPublicEventsAsync(RootPublicEventMaintenance.Work work, CancellationToken token)
    {
        // An empty maintenance pass takes a read snapshot. Only a candidate needs the SQLite writer.
        if (work == RootPublicEventMaintenance.Work.Cleanup)
        {
            var candidates = await InAdmissionTransactionAsync(async (db, ct) =>
                await RootPublicEventPublications.FindCleanupAsync(db, await ReadClockAsync(db, ct), ct), token, readOnly: true);
            return candidates.Count > 0 &&
                await WriteAsync((db, now, ct) => RootPublicEventPublications.CleanupAsync(db, candidates, now, ct), token);
        }

        var candidate = await InAdmissionTransactionAsync((db, ct) => RootPublicEventLiveWaits.FindAsync(db, ct), token, readOnly: true);
        return candidate is not null && await WriteAsync((db, ct) => RootPublicEventLiveWaits.CatchUpAsync(db, candidate, ct), token);
    }

    internal async Task<Contract.Admission> PublishPublicEventAsync(string tenant, string key, string id, string? payload,
        Contract.AddOptions? options, CancellationToken token)
    {
        if (RootPublicEventPublications.Validate(key, id, payload, options) is { } refusal) return refusal;
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Input);
        return await WriteAsync((db, now, ct) => RootEventAdmission.PublishOutsideAsync(db, tenant, key, id, payload, now,
            options?.KeepFor ?? TimeSpan.Zero, deduplicationWindow, attempt, ct), token, attempt);
    }
}
