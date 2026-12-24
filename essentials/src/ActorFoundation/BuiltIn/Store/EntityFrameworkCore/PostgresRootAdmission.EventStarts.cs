using System.Data;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal async Task<EventRegistrationResult> ApplyEventStartsAsync(string tenant, string slot, long revision,
        IReadOnlyList<EventStartRegistration> registrations, CancellationToken token)
    {
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        var result = await RootEventStarts.ApplyAsync(db, tenant, slot, revision, registrations, token);
        await transaction.CommitAsync(token);
        return result;
    }

    internal Task<IReadOnlyList<EventStartTarget>> ListEventStartsAsync(string tenant, string? after, CancellationToken token) =>
        ReadEventStartsAsync(db => RootEventStarts.ListAsync(db, tenant, after, token), token);

    internal Task<long> ReadEventStartTailAsync(string tenant, CancellationToken token) =>
        ReadEventStartsAsync(db => RootEventStarts.ReadPendingTailAsync(db, tenant, token), token);

    internal Task<IReadOnlyList<EventStartScanItem>> ReadEventStartPageAsync(string tenant, long after, long through, int limit,
        CancellationToken token) =>
        ReadEventStartsAsync(db => RootEventStarts.ReadPendingPageAsync(db, tenant, after, through, limit, token), token);

    internal Task<Contract.Admission> AdmitEventStartAsync(string tenant, string target,
        Func<EventStartTarget, Contract.StartSpec> start, ProtectRootStartAsync protect, CancellationToken caller) =>
        RootEventStarts.RelayAsync(target, start,
            token => ReadEventStartsAsync(db => RootEventStarts.ReadWorkAsync(db, tenant, target, token), token),
            async (spec, token) =>
            {
                var result = await AdmitProtectedRootAsync(tenant, target, spec, null, null, protect, token, caller, eventTarget: target);
                return result is null ? null : new(result.Duplicate ? Contract.AdmissionOutcome.Duplicate : Contract.AdmissionOutcome.Accepted,
                    new Contract.ActorRef(result.Reference));
            }, caller);

    internal Task<bool> ConfirmEventStartRegistrationDrainedAsync(string tenant, string slot, long revision, CancellationToken token) =>
        ReadEventStartsAsync(db => RootEventStarts.ConfirmDrainedAsync(db, tenant, slot, revision, token), token);

    internal Task<int> PruneSettledEventStartsAsync(string tenant, CancellationToken token) =>
        ReadEventStartsAsync(db => RootEventStarts.PruneSettledAsync(db, tenant, token), token);

    private async Task<T> ReadEventStartsAsync<T>(Func<KernelDb, Task<T>> read,
        CancellationToken token)
    {
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        var result = await read(db);
        await transaction.CommitAsync(token);
        return result;
    }
}
