using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal static class InlineBirths
{
    /// <summary>
    /// Turns a preparation into the birth and the receipt of a workflow whose first turn already ran. False when the start is late, or when another
    /// start of the same operation holds the receipt. The transaction must then end without a commit.
    /// </summary>
    internal static async Task<bool> TryCreateAsync(ActorDb db, DbContext engine, PreparedRootStart prepared, string? executable,
        long now, long until, CancellationToken token)
    {
        if (now >= prepared.Deadline || !await db.RemovePreparationAsync(engine, prepared, token)) return false;
        if (!await ActorBirths.TryClaimReceiptAsync(ActorRowLocks.For(engine), engine, prepared.Tenant, prepared.Operation, prepared.Reference, now, until, token))
            return false;

        AddBirth(engine, prepared, executable);
        try { await engine.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (EfRelationalExceptionClassifier.IsUniqueConstraintViolation(error)) { return false; }
        return true;
    }

    internal static void AddReceipt(DbContext engine, PreparedRootStart prepared, long until) =>
        ActorBirths.AddReceipt(engine, prepared.Tenant, prepared.Operation, prepared.Reference, until);

    internal static void AddBirth(DbContext engine, PreparedRootStart prepared, string? executable) =>
        ActorBirths.Add(engine, Root(prepared), executable);

    private static ActorBirths.Root Root(PreparedRootStart prepared) =>
        new(prepared.Tenant, prepared.Reference, prepared.Actor, prepared.Partition, "root:" + prepared.Actor,
            prepared.FirstRevision ?? 1, prepared.Fingerprint);
}
