using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The rows of prepared starts. A preparation says that a start selected an executable, before the host protects that executable. The
/// transaction that creates the workflow removes it.
/// </summary>
internal static class PreparedStarts
{
    private const int CleanupPage = 32;

    /// <param name="executable">The executable that the start selected, so that <see cref="HasLiveExecutableAsync"/> sees the start before its birth.</param>
    internal static Task RecordAsync(ActorFoundationDbContext engine, PreparedRootStart prepared, string? executable, CancellationToken token)
    {
        engine.Add(new PreparedStartEntity
        {
            Tenant = prepared.Tenant, Reference = prepared.Reference, Actor = prepared.Actor, Partition = prepared.Partition,
            Operation = prepared.Operation, Fingerprint = prepared.Fingerprint, Executable = executable, Deadline = prepared.Deadline,
            FirstRevision = prepared.FirstRevision
        });
        return engine.SaveChangesAsync(token);
    }

    /// <summary>Removes the exact preparation. False when it is gone.</summary>
    internal static async Task<bool> TryRemoveAsync(ActorFoundationDbContext engine, PreparedRootStart prepared, CancellationToken token) =>
        await Find(engine, prepared).Where(row => row.Deadline == prepared.Deadline).ExecuteDeleteAsync(token) == 1;

    /// <summary>The deadline of the preparation, or null when it is gone.</summary>
    internal static Task<long?> ReadDeadlineAsync(ActorFoundationDbContext engine, PreparedRootStart prepared, CancellationToken token) =>
        Find(engine, prepared).Select(row => (long?)row.Deadline).SingleOrDefaultAsync(token);

    private static IQueryable<PreparedStartEntity> Find(ActorFoundationDbContext engine, PreparedRootStart prepared) =>
        engine.Set<PreparedStartEntity>().Where(row => row.Tenant == prepared.Tenant && row.Reference == prepared.Reference &&
            row.Actor == prepared.Actor && row.Partition == prepared.Partition && row.Operation == prepared.Operation &&
            row.Fingerprint == prepared.Fingerprint && row.FirstRevision == prepared.FirstRevision);

    /// <summary>Removes some of the tenant's preparations whose deadline is at or before <paramref name="now"/>.</summary>
    internal static async Task<int> RemoveExpiredAsync(ActorFoundationDbContext engine, string tenant, long now, CancellationToken token)
    {
        var expired = await engine.Set<PreparedStartEntity>().Where(row => row.Tenant == tenant && row.Deadline <= now)
            .OrderBy(row => row.Deadline).ThenBy(row => row.Reference).Take(CleanupPage).Select(row => row.Reference).ToArrayAsync(token);
        return expired.Length == 0 ? 0
            : await engine.Set<PreparedStartEntity>().Where(row => expired.Contains(row.Reference)).ExecuteDeleteAsync(token);
    }

    /// <summary>Whether the exact prepared workflow was born. The birth stays until the last rows of the retired workflow go.</summary>
    internal static Task<bool> IsBornAsync(ActorFoundationDbContext engine, PreparedRootStart prepared, CancellationToken token) =>
        Birth(engine, prepared).AnyAsync(token);

    private static IQueryable<RootBirthEntity> Birth(ActorFoundationDbContext engine, PreparedRootStart prepared)
    {
        var (creator, firstRevision) = (CreatorId(prepared), prepared.FirstRevision ?? 1);
        return engine.Set<RootBirthEntity>().Where(birth => birth.Tenant == prepared.Tenant && birth.Reference == prepared.Reference &&
            birth.Actor == prepared.Actor && birth.Partition == prepared.Partition && birth.Creation == 1 && birth.Creator == creator &&
            birth.FirstRevision == firstRevision && birth.Fingerprint == prepared.Fingerprint);
    }

    /// <summary>Whether a workflow that has not retired, or a preparation, selects the executable.</summary>
    internal static Task<bool> HasLiveExecutableAsync(ActorFoundationDbContext engine, string tenant, string executable, CancellationToken token) =>
        // One query, because a preparation becomes a birth.
        engine.Set<RootBirthEntity>()
            .Where(birth => birth.Tenant == tenant && birth.Executable == executable && !engine.Set<StoredActor>()
                .Any(workflow => workflow.Id == birth.Actor && workflow.Partition == birth.Partition && workflow.Retired))
            .Select(birth => birth.Reference)
            .Concat(engine.Set<PreparedStartEntity>().Where(row => row.Tenant == tenant && row.Executable == executable).Select(row => row.Reference))
            .AnyAsync(token);

    internal static async Task<RootStartProof> ReadProofAsync(ActorFoundationDbContext engine, PreparedRootStart prepared, CancellationToken token)
    {
        if (await Birth(engine, prepared).AnyAsync(birth => engine.Set<StoredActor>().Any(workflow =>
                workflow.Id == birth.Actor && workflow.Partition == birth.Partition && workflow.Tenant == birth.Tenant &&
                workflow.Reference == birth.Reference && workflow.Retired && workflow.Status != (int)InstanceStatus.Running &&
                workflow.TerminalRevision > 0 && workflow.TerminalAt != null && workflow.WriteRevision == workflow.Revision), token))
            return RootStartProof.BirthRetired;

        var creator = CreatorId(prepared);
        var isKnown = await engine.Set<PreparedStartEntity>().Where(row => row.Reference == prepared.Reference).Select(row => row.Reference)
            .Concat(engine.Set<RootBirthEntity>().Where(birth => birth.Reference == prepared.Reference || birth.Actor == prepared.Actor)
                .Select(birth => birth.Reference))
            .Concat(engine.Set<StoredActor>().Where(workflow => workflow.Partition == prepared.Partition && workflow.Id == prepared.Actor)
                .Select(workflow => workflow.Id))
            .Concat(engine.Set<StoredMessage>().Where(message => message.InboxScope == 0 && message.Id == creator).Select(message => message.Id))
            .AnyAsync(token);
        return isKnown ? RootStartProof.Unresolved : RootStartProof.PreparationDisarmed;
    }

    /// <summary>
    /// Turns a preparation into the birth and the receipt of a workflow whose first turn already ran. False when the start is late, or when another
    /// start of the same operation holds the receipt. The transaction must then end without a commit.
    /// </summary>
    internal static async Task<bool> TryCreateAsync(EngineDialect dialect, ActorFoundationDbContext engine, PreparedRootStart prepared, string? executable,
        long now, long until, CancellationToken token)
    {
        if (now >= prepared.Deadline || !await TryRemoveAsync(engine, prepared, token)) return false;
        var receipt = await dialect.Hold<StartReceiptEntity>(engine, "\"Tenant\" = {0} AND \"Operation\" = {1}", prepared.Tenant, prepared.Operation)
            .SingleOrDefaultAsync(token);
        if (receipt?.Until >= now) return false;

        if (receipt is null) AddReceipt(engine, prepared, until);
        else (receipt.Reference, receipt.Until) = (prepared.Reference, until);
        AddBirth(engine, prepared, executable);
        try { await engine.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (dialect.IsDuplicateKey(error)) { return false; }
        return true;
    }

    internal static void AddReceipt(ActorFoundationDbContext engine, PreparedRootStart prepared, long until) =>
        engine.Add(new StartReceiptEntity { Tenant = prepared.Tenant, Operation = prepared.Operation, Reference = prepared.Reference, Until = until });

    internal static void AddBirth(ActorFoundationDbContext engine, PreparedRootStart prepared, string? executable) =>
        engine.Add(new RootBirthEntity
        {
            Tenant = prepared.Tenant, Reference = prepared.Reference, Actor = prepared.Actor, Partition = prepared.Partition, Creation = 1,
            Creator = CreatorId(prepared), FirstRevision = prepared.FirstRevision ?? 1, Fingerprint = prepared.Fingerprint, Executable = executable
        });

    private static string CreatorId(PreparedRootStart prepared) => "root:" + prepared.Actor;
}
