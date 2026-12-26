using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    // Columns is both what creates the index and what PostgreSQL reports for it, so the startup check compares the two directly.
    private sealed record WorkerIndex(string Name, string Columns, bool Unique = false);

    // One slot holds one job. This unique index is what refuses a second one.
    private static readonly WorkerIndex OriginSlotIndex = new("IX_elsa_engine_worker_assignment_OriginSlot",
        """("Tenant", "OriginPartition", "OriginActor", "OriginCreation", "Slot") WHERE "Slot" IS NOT NULL""", Unique: true);

    private static readonly WorkerIndex PendingResultIndex = new("IX_elsa_engine_worker_assignment_PendingResult",
        """("Partition", "Tenant", "Actor", "Creation", "Generation") WHERE "PendingResult" IS NOT NULL""");

    private static readonly WorkerIndex QueuedIndex = new("IX_elsa_engine_worker_assignment_Queued",
        """("Tenant", "Pool", "Partition", "Actor", "Creation", "Generation") WHERE "Slot" IS NULL AND "ReceiptUntil" IS NULL""");

    private static readonly WorkerIndex ReceiptDueIndex = new("IX_elsa_engine_worker_assignment_ReceiptDue",
        """("Tenant", "ReceiptUntil") WHERE "ReceiptUntil" IS NOT NULL""");

    private static readonly WorkerIndex[] WorkerIndexes = [OriginSlotIndex, PendingResultIndex, QueuedIndex, ReceiptDueIndex];

    // The migrations create these indexes in every store.
    internal static async Task RequireWorkerIndexesAsync(KernelDb db, CancellationToken token)
    {
        if (db.Database.IsNpgsql())
        {
            await RequirePostgresWorkerIndexesAsync(db, WorkerIndexes, token);
            return;
        }
        var installed = await ReadSqliteDefinitionsAsync(db, token);
        RequireWorkerIndexes(WorkerIndexes, index => installed.Contains(SqliteWorkerIndex(index)));
    }

    // PostgreSQL renders each key with the order, collation and operator class that differ from its column's defaults. The columns
    // themselves must sort by "C", as the store's queries do. Storage options do not matter here.
    private static async Task RequirePostgresWorkerIndexesAsync(KernelDb db, WorkerIndex[] expected, CancellationToken token)
    {
        var names = Array.ConvertAll(expected, index => index.Name);
        var installed = await db.Database.SqlQuery<WorkerIndex>($$"""
            SELECT c.relname::text AS "Name", i.indisunique AS "Unique",
                regexp_replace(pg_catalog.pg_get_indexdef(i.indexrelid, 0, true), '^.* USING "?btree"? | WITH \([^)]*\)', '', 'g') AS "Columns"
            FROM pg_catalog.pg_index i JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid
            WHERE i.indrelid = '"elsa_engine_worker_assignment"'::regclass AND c.relname = ANY ({{names}})
                AND i.indisvalid AND i.indisready AND i.indislive
                AND NOT EXISTS (SELECT 1 FROM unnest(i.indcollation) key(id) WHERE key.id NOT IN (0, 'pg_catalog."C"'::regcollation))
            """).ToListAsync(token);
        RequireWorkerIndexes(expected, installed.Contains);
    }

    // The host stops on this, so it names the index and says how to continue.
    private static void RequireWorkerIndexes(WorkerIndex[] expected, Predicate<WorkerIndex> isInstalled)
    {
        if (Array.Find(expected, index => !isInstalled(index)) is { } index)
            throw new StoreFormatException(
                $"The worker index {index.Name} is missing or differs from this build. Create it again as this build's engine migration defines it, then restart.");
    }

    private static SqliteDefinition SqliteWorkerIndex(WorkerIndex index) =>
        new("index", index.Name, "elsa_engine_worker_assignment",
            $"""CREATE {(index.Unique ? "UNIQUE " : "")}INDEX "{index.Name}" ON "elsa_engine_worker_assignment" {index.Columns}""");
}
