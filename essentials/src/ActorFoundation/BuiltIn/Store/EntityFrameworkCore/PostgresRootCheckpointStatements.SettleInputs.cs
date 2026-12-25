using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootCheckpointStatements
{
    // The due FIFO prefix a turn settles, locked in the poll's order.
    internal static async Task<List<MessageEntity>> LockSettledInputsAsync(KernelDb db, string reference, CreationAddress actor, int home,
        IReadOnlyList<InboxKey> expected, bool suspended, bool includePrivateInputs, bool parked,
        CancellationToken cancellationToken)
    {
        var includePrivate = includePrivateInputs || parked && !suspended;
        var cascadeOnly = expected.Any(key => key.Id.StartsWith(EfStore.ChildCascadePrefix(reference), StringComparison.Ordinal))
            ? "AND " + EfStore.RootChildCascadeRow : "";
        var operatorOnly = !suspended ? "" : !parked ? $"""
            AND (m."Id" >= 'operator/' AND m."Id" < 'operator0' OR EXISTS (SELECT 1 FROM "elsa_engine_actor" i
                WHERE i."Id" = m."Target" AND i."Partition" = m."Partition" AND {EfStore.RootChildTerminatePredicate("m", "i")}))
            """ : """AND "Id" >= 'operator/' AND "Id" < 'operator0'""";
        var parkArrivals = parked ? """AND ("ReplyTo" IS NULL OR "Id" >= 'operator/' AND "Id" < 'operator0')""" : "";
        var childPark = parked ? $"""
            AND EXISTS (SELECT 1 FROM "elsa_engine_actor" i WHERE i."Id" = m."Target" AND i."Partition" = m."Partition"
                AND {EfStore.RootChildParkInputs("m", "i")})
            """ : "";
        // The settled prefix follows the poll's order, which puts a pending released cohort first.
        var cohort = !(parked || suspended)
            ? $"""AND EXISTS (SELECT 1 FROM "elsa_engine_actor" i WHERE i."Id" = m."Target" AND i."Partition" = m."Partition" {EfStore.RootReleasedCohortFilter()})""" : "";
        return await db.Messages.FromSqlRaw($$"""
            SELECT * FROM "elsa_engine_message" m WHERE "Target" = {0} AND "Partition" = {1}
                AND ("InboxScope" = {2} OR {5} AND "InboxScope" = {3}) AND "EventMatch" IS NULL
                AND NOT "Done" AND "Due" <= {{EfStore.RootClockMilliseconds}} {{operatorOnly}} {{parkArrivals}} {{childPark}} {{cohort}} {{cascadeOnly}}
            ORDER BY "Seq" LIMIT {4} FOR UPDATE OF m
            """, actor.Id, home, InboxKey.FoundationOccurrenceScope, EfStore.RootSelfScope, expected.Count, includePrivate).AsNoTracking().ToListAsync(cancellationToken);
    }

    // Deletes the consumed private self rows. The caller compares the count.
    internal static Task<int> DeleteSettledSelfRowsAsync(KernelDb db, string[] consumed, CreationAddress actor, int home,
        CancellationToken cancellationToken) => db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "elsa_engine_message" WHERE "InboxScope" = {EfStore.RootSelfScope} AND "Id" = ANY({consumed})
                 AND "Target" = {actor.Id} AND "Partition" = {home} AND NOT "Done" AND "EventMatch" IS NULL AND "KeepUntil" IS NULL
            """, cancellationToken);

    // Deletes the settled child notices, child inputs and cascades. The caller compares the count.
    internal static Task<int> DeleteSettledNoticesAsync(KernelDb db, string[] notices, CreationAddress actor, int home,
        CancellationToken cancellationToken) => db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "elsa_engine_message" WHERE "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "Id" = ANY({notices})
                AND "Target" = {actor.Id} AND "Partition" = {home} AND NOT "Done" AND "EventMatch" IS NULL AND "KeepUntil" IS NULL
            """, cancellationToken);

    // Marks the settled retained occurrences done. The caller compares the count.
    internal static Task<int> SettleOccurrencesAsync(KernelDb db, string[] ids, CreationAddress actor, int home,
        CancellationToken cancellationToken) => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_message" SET "Done" = true, "Payload" = NULL, "Start" = NULL, "ReplyTo" = NULL
            WHERE "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "Id" = ANY({ids}) AND "EventMatch" IS NULL
                AND NOT "Done" AND "Target" = {actor.Id} AND "Partition" = {home} AND "KeepUntil" IS NOT NULL
            """, cancellationToken);
}
