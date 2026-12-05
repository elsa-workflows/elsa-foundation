using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal static FormattableString WithAdmissionSource(FormattableString query, PinnedRootSource? pin,
        string placeholder, int tableCount, string tables, bool requirePermanentDirectRelations = false)
    {
        if (pin is null)
            return FormattableStringFactory.Create(query.Format.Replace(placeholder, """SELECT true AS "SourceReady" """, StringComparison.Ordinal),
                query.GetArguments());

        // A schema rename can redirect unqualified relation names despite the earlier table locks.
        // Recheck the physical marker and target lineage in each receipt or creator statement.
        var markerId = Placeholder(query.ArgumentCount);
        var markerOid = Placeholder(query.ArgumentCount + 1);
        var namespaceOid = Placeholder(query.ArgumentCount + 2);
        const string permanentDirect = """
            AND relation.relpersistence = 'p'
            AND NOT relation.relrowsecurity AND NOT relation.relforcerowsecurity
            AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_inherits i WHERE i.inhparent = relation.oid OR i.inhrelid = relation.oid)
            """;
        var source = $$"""
            SELECT EXISTS (
                SELECT 1 FROM "KernelStoreVersions" v JOIN pg_catalog.pg_class marker ON marker.oid = v.tableoid
                WHERE v."Id" = {{markerId}} AND marker.oid::bigint = {{markerOid}}
                    AND marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"')
                    AND marker.relnamespace::bigint = {{namespaceOid}}
                    AND (SELECT count(*) FROM (VALUES {{tables}}) required(name)
                        JOIN pg_catalog.pg_class relation ON relation.oid = pg_catalog.to_regclass(required.name)
                            AND relation.relkind = 'r' AND relation.relnamespace = marker.relnamespace
                            {{(requirePermanentDirectRelations ? permanentDirect : "")}}) = {{tableCount}}
            ) AS "SourceReady"
            """;
        return FormattableStringFactory.Create(query.Format.Replace(placeholder, source, StringComparison.Ordinal),
            [.. query.GetArguments(), StoreVersionEntity.MarkerId, (long)pin.Marker, (long)pin.Namespace]);

        static string Placeholder(int index) => "{" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
    }

    internal static RootIssuer ReadIssuer(NpgsqlDataReader reader) => new(reader.GetFieldValue<byte[]>(0), reader.GetInt32(1));

    internal static Task<TRow?> ReadGuardedAdmissionAsync<TRow>(KernelDb db, NpgsqlBatchCommand lookup,
        Func<NpgsqlDataReader, TRow> read, CancellationToken token) where TRow : class =>
        ReadGuardedAdmissionAsync<TRow?>(db, [lookup], async (reader, _, ct) =>
            await reader.ReadAsync(ct) ? read(reader) : null, token);

    // The current transaction of a profile with a separate format lock, at READ COMMITTED.
    internal static bool HoldsAdvisoryFormatLock(KernelDb db) => db.SeparateRootFormatLock &&
        db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel
            is System.Data.IsolationLevel.ReadCommitted or System.Data.IsolationLevel.ReadUncommitted;

    // This batch is never prepared ahead of its execution. Its statements must be parsed one after the other, each after
    // the one before it has run: the pin sets the search path that the following statements resolve their names under.
    internal static async Task<TRow> ReadGuardedAdmissionAsync<TRow>(KernelDb db, IReadOnlyList<NpgsqlBatchCommand> operation,
        Func<NpgsqlDataReader, uint, CancellationToken, Task<TRow>> read, CancellationToken token)
    {
        var current = db.Database.CurrentTransaction!;
        try
        {
            // Take the shared format lock first. A fresh statement then samples both markers, including a revision row
            // inserted by the transaction that held the lock. Batch the statements to keep one round trip.
            var separateLock = db.SeparateRootFormatLock;
            var transaction = (NpgsqlTransaction)current.GetDbTransaction();
            // At READ COMMITTED the lock is the advisory one. A stricter level fixes its snapshot in the statement that
            // would take it, so there the marker rows are locked as before.
            var advisoryLock = HoldsAdvisoryFormatLock(db);
            var marker = new NpgsqlBatchCommand(StoreDefinitionsRevision.AddPostgresStampSql($"""
                SELECT v."StoreSchema", v."MessageProtocol", v."JournalCodec", /*definitions-stamp*/, v.tableoid,
                    {StoreFormatLock.GenerationSql}
                FROM "KernelStoreVersions" v WHERE v."Id" = $1
                """ + (separateLock ? "" : " FOR SHARE OF v"), lockDefinitions: separateLock && !advisoryLock));
            marker.Parameters.Add(new NpgsqlParameter<int> { TypedValue = StoreVersionEntity.MarkerId });
            await using var batch = new NpgsqlBatch(transaction.Connection, transaction);
            if (advisoryLock)
                batch.BatchCommands.Add(new NpgsqlBatchCommand(StoreFormatLock.SharedSql));
            else if (separateLock)
            {
                var gate = new NpgsqlBatchCommand("""SELECT tableoid FROM "KernelStoreVersions" WHERE "Id" = $1 FOR SHARE""");
                gate.Parameters.Add(new NpgsqlParameter<int> { TypedValue = StoreVersionEntity.MarkerId });
                batch.BatchCommands.Add(gate);
            }
            batch.BatchCommands.Add(marker);
            foreach (var command in operation) batch.BatchCommands.Add(command);
            if (db.Database.GetCommandTimeout() is { } timeout)
                batch.Timeout = timeout;
            await using var reader = await batch.ExecuteReaderAsync(token);
            uint? lockedMarker = null;
            if (separateLock)
            {
                if (!await reader.ReadAsync(token))
                {
                    // The advisory lock statement returns no row when the marker table does not resolve. The marker
                    // read after it then failed on the server: move to it, so the missing table is diagnosed below.
                    if (advisoryLock) await reader.NextResultAsync(token);
                    throw new StoreFormatException("The kernel store version marker is missing.");
                }
                lockedMarker = reader.GetFieldValue<uint>(0);
                if (!await reader.NextResultAsync(token))
                    throw new StoreFormatException("The kernel store version marker is missing.");
            }
            if (!await reader.ReadAsync(token))
                throw new StoreFormatException("The kernel store version marker is missing.");
            var sampledMarker = reader.GetFieldValue<uint>(4);
            if (lockedMarker is { } oid && oid != sampledMarker)
                throw new StoreFormatException("The kernel store version marker changed its physical table.");
            EfStore.RequireSnapshotFormat(db, reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetString(3));
            db.SampledFormatGeneration = reader.GetInt32(5);
            if (!await reader.NextResultAsync(token))
                throw new InvalidOperationException("The guarded root lookup did not return a result.");
            return await read(reader, sampledMarker, token);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            // A later relation in the batch may be absent on an older store. Preserve the installed format diagnosis
            // even when draining the failed batch precedes reading its marker result. What the process proved about
            // this source no longer holds either way: the next pinned transaction proves again.
            PostgresProvedSources.Forget(db);
            await current.RollbackAsync(token);
            await EfStore.RequireStoreVersionsAsync(db, token);
            throw new StoreFormatException("The generated-root admission schema is unreadable.", error);
        }
        catch (PostgresException error) when (
            error.SqlState == PostgresErrorCodes.FeatureNotSupported ||
            error.SqlState.StartsWith("42", StringComparison.Ordinal) && error.SqlState != PostgresErrorCodes.InsufficientPrivilege)
        {
            // A shape error can surface while the batch is being read or drained, even on a cached plan.
            PostgresProvedSources.Forget(db);
            await current.RollbackAsync(token);
            await EfStore.RequireStoreVersionsAsync(db, token);
            throw;
        }
    }
}
