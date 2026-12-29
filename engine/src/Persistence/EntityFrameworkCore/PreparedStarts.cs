using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The rows of prepared starts. A preparation says that a start selected an executable, before the host protects that executable. The
/// transaction that creates the workflow removes it.
/// </summary>
internal static class PreparedStarts
{
    private const int CleanupPage = 32;

    /// <param name="executable">The executable that the start selected, so that <see cref="HasLiveExecutableAsync"/> sees the start before its birth.</param>
    internal static Task RecordAsync(EngineDbContext engine, PreparedRootStart prepared, string? executable, CancellationToken token)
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
    internal static async Task<bool> TryRemoveAsync(EngineDbContext engine, PreparedRootStart prepared, CancellationToken token) =>
        await Find(engine, prepared).Where(row => row.Deadline == prepared.Deadline).ExecuteDeleteAsync(token) == 1;

    /// <summary>The deadline of the preparation, or null when it is gone.</summary>
    internal static Task<long?> ReadDeadlineAsync(EngineDbContext engine, PreparedRootStart prepared, CancellationToken token) =>
        Find(engine, prepared).Select(row => (long?)row.Deadline).SingleOrDefaultAsync(token);

    private static IQueryable<PreparedStartEntity> Find(EngineDbContext engine, PreparedRootStart prepared) =>
        engine.Set<PreparedStartEntity>().Where(row => row.Tenant == prepared.Tenant && row.Reference == prepared.Reference &&
            row.Actor == prepared.Actor && row.Partition == prepared.Partition && row.Operation == prepared.Operation &&
            row.Fingerprint == prepared.Fingerprint && row.FirstRevision == prepared.FirstRevision);

    /// <summary>Removes some of the tenant's preparations whose deadline is at or before <paramref name="now"/>.</summary>
    internal static async Task<int> RemoveExpiredAsync(EngineDbContext engine, string tenant, long now, CancellationToken token)
    {
        var expired = await engine.Set<PreparedStartEntity>().Where(row => row.Tenant == tenant && row.Deadline <= now)
            .OrderBy(row => row.Deadline).ThenBy(row => row.Reference).Take(CleanupPage).Select(row => row.Reference).ToArrayAsync(token);
        return expired.Length == 0 ? 0
            : await engine.Set<PreparedStartEntity>().Where(row => expired.Contains(row.Reference)).ExecuteDeleteAsync(token);
    }

    /// <summary>Whether the exact prepared workflow was born. The birth stays until the last rows of the retired workflow go.</summary>
    internal static Task<bool> IsBornAsync(EngineDbContext engine, PreparedRootStart prepared, CancellationToken token) =>
        ActorBirths.IsBornAsync(engine, Root(prepared), token);

    /// <summary>Whether a workflow that has not retired, or a preparation, selects the executable.</summary>
    internal static Task<bool> HasLiveExecutableAsync(EngineDbContext engine, string tenant, string executable, CancellationToken token) =>
        // One query, because a preparation becomes a birth.
        ActorBirths.ExecutableBindings(engine)
            .Where(birth => birth.Tenant == tenant && birth.Executable == executable && !birth.Retired)
            .Select(birth => birth.Reference)
            .Concat(engine.Set<PreparedStartEntity>().Where(row => row.Tenant == tenant && row.Executable == executable).Select(row => row.Reference))
            .AnyAsync(token);

    internal static async Task<RootStartProof> ReadProofAsync(EngineDbContext engine, PreparedRootStart prepared, CancellationToken token)
    {
        var root = Root(prepared);
        if (await ActorBirths.IsRetiredAsync(engine, root, token)) return RootStartProof.BirthRetired;

        var preparations = engine.Set<PreparedStartEntity>().Select(row => row.Reference);
        var isKnown = await ActorBirths.PossibleMatches(engine, root, preparations).AnyAsync(token);
        return isKnown ? RootStartProof.Unresolved : RootStartProof.PreparationDisarmed;
    }

    /// <summary>
    /// Turns a preparation into the birth and the receipt of a workflow whose first turn already ran. False when the start is late, or when another
    /// start of the same operation holds the receipt. The transaction must then end without a commit.
    /// </summary>
    internal static async Task<bool> TryCreateAsync(EngineDialect dialect, EngineDbContext engine, PreparedRootStart prepared, string? executable,
        long now, long until, CancellationToken token)
    {
        if (now >= prepared.Deadline || !await TryRemoveAsync(engine, prepared, token)) return false;
        if (!await ActorBirths.TryClaimReceiptAsync(dialect, engine, prepared.Tenant, prepared.Operation, prepared.Reference, now, until, token))
            return false;

        AddBirth(engine, prepared, executable);
        try { await engine.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (EfRelationalExceptionClassifier.IsUniqueConstraintViolation(error)) { return false; }
        return true;
    }

    internal static void AddReceipt(EngineDbContext engine, PreparedRootStart prepared, long until) =>
        ActorBirths.AddReceipt(engine, prepared.Tenant, prepared.Operation, prepared.Reference, until);

    internal static void AddBirth(EngineDbContext engine, PreparedRootStart prepared, string? executable) =>
        ActorBirths.Add(engine, Root(prepared), executable);

    private static ActorBirths.Root Root(PreparedRootStart prepared) =>
        new(prepared.Tenant, prepared.Reference, prepared.Actor, prepared.Partition, "root:" + prepared.Actor,
            prepared.FirstRevision ?? 1, prepared.Fingerprint);
}
