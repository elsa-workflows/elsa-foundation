using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal async Task<bool> MaintainPublicEventsAsync(RootPublicEventStarts.MaintenanceWork work, CancellationToken token)
    {
        await using var db = create();
        db.Database.SetCommandTimeout(TimeSpan.FromSeconds(2));
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        bool changed;
        if (work == RootPublicEventStarts.MaintenanceWork.Cleanup)
        {
            var sampled = await RootAdmissionStatements.For(db).ReadClockAsync(db, token);
            var candidates = await RootPublicEventPublications.FindCleanupAsync(db, sampled, token);
            if (candidates.Count == 0) return false;
            await RootAdmissionStatements.For(db).LockKeysAsync(db, [.. candidates.Select(candidate => candidate.Key)], token);
            var now = await RootAdmissionStatements.For(db).ReadClockAsync(db, token);
            changed = await RootPublicEventPublications.CleanupAsync(db, candidates, now, token);
        }
        else if (work == RootPublicEventStarts.MaintenanceWork.Live)
        {
            var candidate = await RootPublicEventLiveWaits.FindAsync(db, token);
            if (candidate is null) return false;
            await RootAdmissionStatements.For(db).LockKeysAsync(db, [candidate.Key!], token);
            changed = await RootPublicEventLiveWaits.CatchUpAsync(db, candidate, token);
        }
        else
        {
            var candidate = await RootPublicEventStarts.FindCatchUpAsync(db, token);
            if (candidate is null) return false;
            await RootAdmissionStatements.For(db).LockKeysAsync(db, [candidate.Key!], token);
            changed = await RootPublicEventStarts.CatchUpAsync(db, candidate, token);
        }
        await CommitAsync(db, transaction, token);
        return changed;
    }

    internal async Task<Contract.Admission> PublishPublicEventAsync(string tenant, string key, string id, string? payload,
        Contract.AddOptions? options, CancellationToken token)
    {
        if (RootPublicEventPublications.Validate(key, id, payload, options) is { } refusal) return refusal;
        for (var retry = 0; ; retry++)
        {
            try { return await PublishPublicEventOnceAsync(tenant, key, id, payload, options?.KeepFor ?? TimeSpan.Zero, token); }
            catch (PostgresException error) when (retry < 2 &&
                error.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10 * (retry + 1)), token);
            }
        }
    }

    private async Task<Contract.Admission> PublishPublicEventOnceAsync(string tenant, string key, string id, string? payload,
        TimeSpan retention, CancellationToken token)
    {
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Input);
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        await RootAdmissionStatements.For(db).LockKeysAsync(db, [tenant + "_" + key], token);
        var now = await RootAdmissionStatements.For(db).ReadClockAsync(db, token);
        var result = await RootEventAdmission.PublishOutsideAsync(db, tenant, key, id, payload, now, retention, deduplicationWindow,
            attempt, token);
        await CommitAsync(db, transaction, token);
        if (result.Outcome == Contract.AdmissionOutcome.Accepted) attempt?.Committed();
        return result;
    }

    internal async Task SetPublicEventStartAsync(string tenant, string key, string wait, Contract.StartSpec? spec, CancellationToken token)
    {
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        var qualified = tenant + "_" + key;
        await RootAdmissionStatements.For(db).LockKeysAsync(db, [qualified], token);
        var now = await RootAdmissionStatements.For(db).ReadClockAsync(db, token);
        await RootPublicEventStarts.SetAsync(db, tenant, qualified, wait, spec, now, token);
        await transaction.CommitAsync(token);
    }

    internal static async Task RequirePublicEventHostAsync(KernelDb db, RootPublicEventHost? host, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        if (host is null)
            await RootPublicEventHost.ReadAsync(db, token);
        else
            await RootPublicEventHost.RequireAsync(db, host, token);
        await RootAuthoredStandaloneEvents.ReadTenantAsync(db, token);
        await transaction.CommitAsync(token);
    }
}
