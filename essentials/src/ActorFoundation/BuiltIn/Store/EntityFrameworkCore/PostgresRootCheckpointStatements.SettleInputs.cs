using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootCheckpointStatements
{
    // The due FIFO prefix a turn settles, locked in the poll's order.
    internal static async Task<List<MessageEntity>> LockSettledInputsAsync(KernelDb db, string reference, CreationAddress actor, int home,
        IReadOnlyList<InboxKey> expected, FoundationSelfIssuer? issue, bool suspended, bool includePrivateInputs, bool parked,
        CancellationToken cancellationToken)
    {
        var source = issue is null ? "\"Messages\"" : EfStore.PostgresPrivateInboxView;
        var includePrivate = includePrivateInputs || db.UsesRootPrivateParkInputs && parked && !suspended;
        var cascadeOnly = db.UsesRootChildren && expected.Any(key => key.Id.StartsWith(EfStore.ChildCascadePrefix(reference), StringComparison.Ordinal))
            ? "AND " + EfStore.RootChildCascadeRow : "";
        var operatorOnly = !suspended ? "" : db.UsesRootChildren && !parked ? $"""
            AND (m."Id" LIKE 'operator/%' OR EXISTS (SELECT 1 FROM "Instances" i
                WHERE i."Id" = m."Target" AND i."Partition" = m."Partition" AND {EfStore.RootChildTerminatePredicate("m", "i")}))
            """ : """AND "Id" LIKE 'operator/%'""";
        var parkArrivals = parked && db.UsesRootComposedParkRecovery ? """AND ("ReplyTo" IS NULL OR "Id" LIKE 'operator/%')""" : "";
        var childPark = parked && db.UsesRootChildren ? $"""
            AND EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = m."Target" AND i."Partition" = m."Partition"
                AND {EfStore.RootChildParkInputs("m", "i")})
            """ : "";
        // The settled prefix follows the poll's order, which puts a pending released cohort first.
        var cohort = db.UsesRootParkRecovery && !(db.UsesRootComposedParkRecovery && (parked || suspended))
            ? $"""AND EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = m."Target" AND i."Partition" = m."Partition" {EfStore.RootReleasedCohortFilter(db)})""" : "";
        return await db.Messages.FromSqlRaw($$"""
            SELECT * FROM {{source}} m WHERE "Target" = {0} AND "Partition" = {1}
                AND ("InboxScope" = {2} OR {5} AND "InboxScope" = {3}) AND "EventMatch" IS NULL
                AND NOT "Done" AND "Due" <= {{EfStore.RootClockMilliseconds}} {{operatorOnly}} {{parkArrivals}} {{childPark}} {{cohort}} {{cascadeOnly}}
            ORDER BY "Seq" LIMIT {4} FOR UPDATE OF m
            """, actor.Id, home, InboxKey.FoundationOccurrenceScope, EfStore.RootSelfScope, expected.Count, includePrivate).AsNoTracking().ToListAsync(cancellationToken);
    }

    // Deletes the consumed private self rows. The caller compares the count.
    internal static Task<int> DeleteSettledSelfRowsAsync(KernelDb db, string[] consumed, CreationAddress actor, int home,
        CancellationToken cancellationToken) => db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "InboxScope" = {EfStore.RootSelfScope} AND "Id" = ANY({consumed})
                 AND "Target" = {actor.Id} AND "Partition" = {home} AND NOT "Done" AND "EventMatch" IS NULL AND "KeepUntil" IS NULL
            """, cancellationToken);

    // Deletes the settled child notices, child inputs and cascades. The caller compares the count.
    internal static Task<int> DeleteSettledNoticesAsync(KernelDb db, string[] notices, CreationAddress actor, int home,
        CancellationToken cancellationToken) => db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "Id" = ANY({notices})
                AND "Target" = {actor.Id} AND "Partition" = {home} AND NOT "Done" AND "EventMatch" IS NULL AND "KeepUntil" IS NULL
            """, cancellationToken);

    // Marks the settled retained occurrences done. The caller compares the count.
    internal static Task<int> SettleOccurrencesAsync(KernelDb db, string[] ids, CreationAddress actor, int home, long? retentionMarker,
        CancellationToken cancellationToken) => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Messages" SET "Done" = true, "Payload" = NULL, "Start" = NULL, "ReplyTo" = NULL
            WHERE "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "Id" = ANY({ids}) AND "EventMatch" IS NULL
                AND NOT "Done" AND "Target" = {actor.Id} AND "Partition" = {home} AND "KeepUntil" IS NOT NULL
                AND ({retentionMarker}::bigint IS NULL OR EXISTS (SELECT 1 FROM pg_catalog.pg_class marker
                    JOIN pg_catalog.pg_class source ON source.oid = "Messages".tableoid AND source.relnamespace = marker.relnamespace
                    WHERE marker.oid::bigint = {retentionMarker} AND marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"')))
            """, cancellationToken);
}
