using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using IsolationLevel = System.Data.IsolationLevel;

namespace Kernel.EntityFramework;

/// <summary>
/// What PostgreSQL does in the first round trip of a transaction: it holds the store's format, checks it, and answers the first
/// commands of the transaction.
/// </summary>
internal static class PostgresFormatHold
{
    // A statement that takes its rows as an array parameter and seeks each by key has one good plan, whatever the array
    // holds. PostgreSQL still costs a plan by the array it is given: a short array always beats the generic plan, so a
    // prepared statement of this kind is planned again on every call. A transaction whose work is such statements asks
    // for generic plans. The setting ends with the transaction. It is not for transactions in general: a generic plan
    // cannot use a partial index whose predicate names a constant that the statement passes as a parameter.
    internal const string GenericPlans = "pg_catalog.set_config('plan_cache_mode', 'force_generic_plan', true)";

    /// <summary>
    /// Keeps the store's format from changing until the transaction ends, and refuses a store of another format.
    /// </summary>
    /// <param name="keepPlans">Whether the statements of the transaction keep one plan, whatever their parameters are.</param>
    internal static Task<StoreHead> HoldAsync(KernelDb db, bool keepPlans, CancellationToken token) =>
        HoldAsync(db, keepPlans ? [new("SELECT " + GenericPlans)] : [], static (_, head, _) => Task.FromResult(head), token);

    /// <summary>
    /// Holds the store's format and reads the first-generation bindings of <paramref name="actors"/> and <paramref name="references"/> in
    /// <paramref name="partition"/>. With <paramref name="checkedFences"/> it also locks those unchanged fences and returns the database
    /// time, or null when one changed.
    /// </summary>
    internal static Task<(IReadOnlyList<EfStore.WorkerRoot> Roots, long? FenceTime)> ReadMarkBindingsAsync(KernelDb db, int? partition,
        string[] actors, string[] references, IReadOnlyList<PartitionFence>? checkedFences, CancellationToken token)
    {
        var bindings = new NpgsqlBatchCommand("""
            SELECT "Tenant", "Reference", "Actor", "Partition", "Fingerprint" FROM "elsa_engine_root"
            WHERE ($1::integer IS NULL OR "Partition" = $1) AND "Creation" = 1 AND ("Actor" = ANY($2) OR "Reference" = ANY($3))
            """);
        bindings.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)partition ?? DBNull.Value });
        bindings.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = actors });
        bindings.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = references });
        List<NpgsqlBatchCommand> commands = [bindings];
        if (checkedFences is not null) commands.Add(LockMarkFences(checkedFences));
        return HoldAsync<(IReadOnlyList<EfStore.WorkerRoot>, long?)>(db, commands, async (reader, _, ct) =>
        {
            var roots = new List<EfStore.WorkerRoot>();
            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct))
                roots.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetString(4)));
            if (checkedFences is null) return (roots, null);
            await reader.NextResultAsync(ct);
            await reader.ReadAsync(ct);
            return (roots, reader.IsDBNull(0) ? null : reader.GetInt64(0));
        }, token);
    }

    // In checked mode an otherwise unchanged fence needs only the ordered row locks. All mark DML
    // is sent after the checked result and runs while these exact epoch/position rows remain locked.
    private static NpgsqlBatchCommand LockMarkFences(IReadOnlyList<PartitionFence> fences)
    {
        var command = new NpgsqlBatchCommand($"""
            WITH locked AS MATERIALIZED (
                SELECT p."Id"
                FROM unnest($1::integer[], $2::bigint[], $3::bigint[]) AS wanted(id, epoch, position)
                JOIN "elsa_engine_partition" p ON p."Id" = wanted.id AND p."Epoch" = wanted.epoch AND p."Position" = wanted.position
                ORDER BY p."Id" FOR UPDATE OF p
            )
            SELECT CASE WHEN (SELECT count(*) FROM locked) = cardinality($1)
                THEN {EfStore.RootClockMilliseconds} END
            """);
        command.Parameters.Add(new NpgsqlParameter<int[]> { TypedValue = fences.Select(fence => fence.Partition).ToArray() });
        command.Parameters.Add(new NpgsqlParameter<long[]> { TypedValue = fences.Select(fence => fence.Epoch).ToArray() });
        command.Parameters.Add(new NpgsqlParameter<long[]> { TypedValue = fences.Select(fence => fence.Position).ToArray() });
        return command;
    }

    /// <summary>Sends <paramref name="commands"/> in the round trip that holds the format. <paramref name="read"/> starts before the first of their results.</summary>
    private static async Task<T> HoldAsync<T>(KernelDb db, IReadOnlyList<NpgsqlBatchCommand> commands,
        Func<NpgsqlDataReader, StoreHead, CancellationToken, Task<T>> read, CancellationToken token)
    {
        var current = db.Database.CurrentTransaction!;
        var transaction = (NpgsqlTransaction)current.GetDbTransaction();
        try
        {
            await using var batch = new NpgsqlBatch(transaction.Connection, transaction);
            // At READ COMMITTED the lock is the advisory one. A stricter level fixes its snapshot in the statement that
            // would take it, so there the version row is locked.
            if (transaction.IsolationLevel is IsolationLevel.ReadCommitted or IsolationLevel.ReadUncommitted)
                batch.BatchCommands.Add(new(StoreFormatLock.SharedSql));
            else
                batch.BatchCommands.Add(VersionCommand("""SELECT 1 FROM "elsa_engine_store_version" WHERE "Id" = $1 FOR SHARE"""));
            batch.BatchCommands.Add(VersionCommand($"""
                SELECT version."StoreSchema", version."MessageProtocol", version."JournalCodec", {EfStore.RootClockMilliseconds}, issuer."Key", issuer."PartitionCount"
                FROM "elsa_engine_store_version" version LEFT JOIN "elsa_engine_reference_issuer" issuer ON issuer."Singleton"
                WHERE version."Id" = $1
                """));
            foreach (var command in commands) batch.BatchCommands.Add(command);
            if (db.Database.GetCommandTimeout() is { } timeout) batch.Timeout = timeout;
            await using var reader = await batch.ExecuteReaderAsync(token);
            if (!await reader.NextResultAsync(token) || !await reader.ReadAsync(token))
                throw new StoreFormatException("The kernel store version marker is missing.");
            EfStore.RequireSnapshotFormat(db, reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
            var head = new StoreHead(reader.GetInt64(3), reader.IsDBNull(4) ? null : new(reader.GetFieldValue<byte[]>(4), reader.GetInt32(5)));
            return await read(reader, head, token);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            // A store of another format can lack the table. Report the format rather than the table.
            await current.RollbackAsync(token);
            await EfStore.RequireStoreVersionsAsync(db, token);
            throw new StoreFormatException("The kernel store schema is unreadable.", error);
        }

        static NpgsqlBatchCommand VersionCommand(string sql)
        {
            var command = new NpgsqlBatchCommand(sql);
            command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = StoreVersionEntity.MarkerId });
            return command;
        }
    }
}
