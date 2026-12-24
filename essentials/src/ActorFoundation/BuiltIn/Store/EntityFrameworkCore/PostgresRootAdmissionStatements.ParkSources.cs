using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    private const string ParkSources = """
        LOCK TABLE "FoundationRootIssuer", "FoundationRootBirths", "Instances", "Messages", "Partitions", "Nodes",
            "Journal", "Subscriptions", "FoundationDirectReceipts", "FoundationActorList", "FoundationRootReceipts", "Events"
        IN ACCESS SHARE MODE
        """;
    private const string ParkRecoverySources = """
        LOCK TABLE "FoundationRootIssuer", "FoundationRootBirths", "Instances", "Messages", "Partitions", "Nodes",
            "Journal", "Subscriptions", "FoundationDirectReceipts", "FoundationActorList", "FoundationRootReceipts", "Events",
            "FoundationOperatorReceipts"
        IN ACCESS SHARE MODE
        """;

    internal static async Task<(IReadOnlyList<EfStore.WorkerRoot> Roots, PinnedMarkSource Source, long? FenceTime)> PinRootMarkBindingsAsync(
        KernelDb db, int? partition, string[] actors, string[] references, IReadOnlyList<PartitionFence>? checkedFences, CancellationToken token)
    {
        var bindings = new NpgsqlBatchCommand("""
            SELECT marker.oid, marker.relnamespace, messages.oid, b."Tenant", b."Reference", b."Actor", b."Partition", b."Fingerprint"
            FROM pg_catalog.pg_class marker
            JOIN pg_catalog.pg_class messages ON messages.oid = pg_catalog.to_regclass('"Messages"')
                AND messages.relnamespace = marker.relnamespace AND messages.relkind = 'r'
            LEFT JOIN "FoundationRootBirths" b ON ($1::integer IS NULL OR b."Partition" = $1) AND b."Creation" = 1
                AND (b."Actor" = ANY($2) OR b."Reference" = ANY($3))
            WHERE marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"')
                AND EXISTS (SELECT 1 FROM pg_catalog.pg_class birth
                    WHERE birth.oid = pg_catalog.to_regclass('"FoundationRootBirths"')
                        AND birth.relnamespace = marker.relnamespace AND birth.relkind = 'r')
            """);
        bindings.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)partition ?? DBNull.Value });
        bindings.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = actors });
        bindings.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = references });
        var read = new MarkSourceRead(bindings, checkedFences is null ? null : LockMarkFences(checkedFences));
        await PinRootParkSourcesAsync(db, loadIssuer: false, pinSequencedJournal: false, token, read);
        return (read.Roots, read.Source!, read.FenceTime);
    }

    // In checked mode an otherwise unchanged fence needs only the ordered row locks. All mark DML
    // is sent after the checked result and runs while these exact epoch/position rows remain locked.
    private static NpgsqlBatchCommand LockMarkFences(IReadOnlyList<PartitionFence> fences)
    {
        var command = new NpgsqlBatchCommand("""
            WITH marker AS MATERIALIZED (
                SELECT oid, relnamespace FROM pg_catalog.pg_class
                WHERE oid = pg_catalog.to_regclass('"KernelStoreVersions"')
            ), locked AS MATERIALIZED (
                SELECT p."Id"
                FROM unnest($1::integer[], $2::bigint[], $3::bigint[]) AS wanted(id, epoch, position)
                JOIN "Partitions" p ON p."Id" = wanted.id AND p."Epoch" = wanted.epoch AND p."Position" = wanted.position
                JOIN pg_catalog.pg_class source ON source.oid = p.tableoid AND source.relkind = 'r'
                JOIN marker ON marker.relnamespace = source.relnamespace
                ORDER BY p."Id" FOR UPDATE OF p
            )
            SELECT marker.oid, marker.relnamespace, CASE WHEN (SELECT count(*) FROM locked) = cardinality($1)
                THEN (extract(epoch from clock_timestamp()) * 1000)::bigint END
            FROM marker
            """);
        command.Parameters.Add(new NpgsqlParameter<int[]> { TypedValue = fences.Select(fence => fence.Partition).ToArray() });
        command.Parameters.Add(new NpgsqlParameter<long[]> { TypedValue = fences.Select(fence => fence.Epoch).ToArray() });
        command.Parameters.Add(new NpgsqlParameter<long[]> { TypedValue = fences.Select(fence => fence.Position).ToArray() });
        return command;
    }

    internal static async Task<PinnedRootSource> PinRootParkSourcesAsync(KernelDb db, bool loadIssuer, bool pinSequencedJournal,
        CancellationToken token, MarkSourceRead? markRead = null, bool pinInlinePreparation = false, bool genericPlans = false,
        bool prove = false)
    {
        // The table locks and the catalog proof are sent only by a transaction that has to prove. Any other one compares
        // what it reads with what this process proved (PostgresProvedSources).
        var keeps = HoldsAdvisoryFormatLock(db);
        var trusted = prove || !keeps ? null : PostgresProvedSources.Trusted(db, pinSequencedJournal);
        var forgotten = PostgresProvedSources.Forgotten;
        // Every Park set that admits operator commands, Recover or a composed one, pins their receipts too.
        var receipts = db.UsesRootOperatorProtocol;
        var childLedger = db.UsesRootChildren;
        var failedDeliveryRecovery = db.UsesFailedDeliveryRecovery;
        var lockTables = receipts ? ParkRecoverySources : ParkSources;
        if (pinInlinePreparation)
            lockTables = lockTables.Replace("IN ACCESS SHARE MODE", ", \"FoundationPreparedRootStarts\" IN ACCESS SHARE MODE", StringComparison.Ordinal);
        if (childLedger)
            lockTables = lockTables.Replace("IN ACCESS SHARE MODE", ", \"FoundationRootChildCascades\" IN ACCESS SHARE MODE", StringComparison.Ordinal);

        if (failedDeliveryRecovery)
            lockTables = lockTables.Replace("IN ACCESS SHARE MODE", ", ONLY \"FoundationParkSkippedEvents\" IN ACCESS SHARE MODE", StringComparison.Ordinal);

        var pin = new NpgsqlBatchCommand($"""
            SELECT pg_catalog.set_config('search_path', 'pg_catalog,' || pg_catalog.quote_ident(ns.nspname) || ',pg_temp', true),
                c.oid, c.relnamespace{(genericPlans ? ", " + GenericPlans : "")}
            FROM "KernelStoreVersions" v
            JOIN pg_catalog.pg_class c ON c.oid = v.tableoid
            JOIN pg_catalog.pg_namespace ns ON ns.oid = c.relnamespace
            WHERE v."Id" = $1
            """);
        pin.Parameters.Add(new NpgsqlParameter<int> { TypedValue = StoreVersionEntity.MarkerId });
        var journalReady = db.UsesMigrations ? pinSequencedJournal ? ", true" : "" : pinSequencedJournal ? ", " + EfStore.PostgresSequencedJournalReady("marker.oid") +
            (db.UsesRootPlayback ? " AND " + EfStore.PostgresPlaybackReady("marker.oid", db.UsesRootPlaybackDescendants) : "") : "";
        var lineageReady = db.UsesRootScheduleLineage && !db.UsesMigrations ? " AND " + RootScheduleLineage.PostgresReady("marker.oid") : "";
        var validate = new NpgsqlBatchCommand($$"""
            SELECT marker.oid, marker.relnamespace, (
                SELECT count(*) = $1
                FROM (VALUES ('"KernelStoreVersions"'), ('"FoundationRootIssuer"'), ('"FoundationRootBirths"'),
                    ('"Instances"'), ('"Messages"'), ('"Partitions"'), ('"Nodes"'), ('"Journal"'), ('"Subscriptions"'),
                    ('"FoundationDirectReceipts"'), ('"FoundationActorList"'), ('"FoundationRootReceipts"'), ('"Events"'),
                    ('"FoundationOperatorReceipts"'), ('"FoundationRootChildCascades"'), ('"FoundationParkSkippedEvents"')) required(name)
                JOIN pg_catalog.pg_class c ON c.oid = pg_catalog.to_regclass(required.name) AND c.relkind = 'r'
                    AND c.relnamespace = marker.relnamespace
                WHERE ($2 OR required.name <> '"FoundationOperatorReceipts"')
                    AND ($3 OR required.name <> '"FoundationRootChildCascades"')
                    AND ($4 OR required.name <> '"FoundationParkSkippedEvents"')){{lineageReady}}{{journalReady}}
            FROM pg_catalog.pg_class marker WHERE marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"')
            """);
        validate.Parameters.Add(new NpgsqlParameter<int> { TypedValue = (receipts ? 14 : 13) + (childLedger ? 1 : 0) + (failedDeliveryRecovery ? 1 : 0) });
        validate.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = receipts });
        validate.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = childLedger });
        validate.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = failedDeliveryRecovery });

        // Resolve lock targets after setting the local search path. The batch contains only reads and locks.
        // Before sending any business SQL, confirm the locked relations belong to the same physical marker.
        List<NpgsqlBatchCommand> proof = [new(lockTables)];
        // Keep the validated lineage table free of user DDL for the whole proof.
        if (db.UsesRootScheduleLineage) proof.Add(new(RootScheduleLineage.PostgresLock));
        // Keep trigger state stable while it is proved. ROW EXCLUSIVE permits other
        // writers but conflicts with ALTER TABLE ... ENABLE/DISABLE TRIGGER.
        if (pinSequencedJournal)
        {
            var tables = """LOCK TABLE "Journal", "FoundationSequencedJournal" """;
            if (db.UsesRootPlayback)
                tables += """, "FoundationJournalPlayback", "FoundationJournalPlaybackInvalid" """;
            if (db.UsesRootPlaybackDescendants)
                tables += """, "FoundationJournalPlaybackScopes" """;
            proof.Add(new(tables + " IN ROW EXCLUSIVE MODE"));
        }
        proof.Add(validate);
        List<NpgsqlBatchCommand> commands = [pin];
        if (trusted is null) commands.AddRange(proof);
        if (pinInlinePreparation)
        {
            commands.Add(new("""SELECT issuer."Key", issuer."Partitions", marker.oid, prepared.oid::bigint """ +
                PostgresRootAdmissionStatements.RootIssuerSource + """

                JOIN pg_catalog.pg_class prepared ON prepared.oid = pg_catalog.to_regclass('"FoundationPreparedRootStarts"')
                    AND prepared.relkind = 'r' AND prepared.relnamespace = marker.relnamespace
                WHERE issuer."Singleton" FOR SHARE OF issuer
                """));
        }
        else if (loadIssuer) commands.Add(new("""SELECT issuer."Key", issuer."Partitions", marker.oid """ + PostgresRootAdmissionStatements.RootIssuerSource));
        if (markRead is not null)
        {
            commands.Add(markRead.Bindings);
            if (markRead.Fence is { } fence) commands.Add(fence);
        }
        try
        {
            var source = await ReadGuardedAdmissionAsync<PinnedRootSource>(db, commands, ReadSourceAsync, token);
            var generation = db.SampledFormatGeneration ?? 0;
            if (trusted is not null)
            {
                if (trusted.Marker == source.Marker && trusted.Schema == source.Namespace && trusted.Generation == generation)
                    return source;
                // Another marker table, another schema or a generation that a migration or an installer wrote: what this
                // process proved is not about this source. Prove it in this transaction, before any write. The batch
                // above sent only reads and locks, and what it read is handed on only when the proof holds.
                PostgresProvedSources.Forget(db);
                forgotten = PostgresProvedSources.Forgotten;
                var transaction = (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
                await using var batch = new NpgsqlBatch(transaction.Connection, transaction);
                foreach (var command in proof) batch.BatchCommands.Add(command);
                if (db.Database.GetCommandTimeout() is { } timeout) batch.Timeout = timeout;
                await using var reader = await batch.ExecuteReaderAsync(token);
                await RequireProofAsync(reader, source.Marker, source.Namespace, first: true, token);
            }
            if (keeps) PostgresProvedSources.Record(db, source.Marker, source.Namespace, generation, pinSequencedJournal, forgotten);
            return source;
        }
        catch (Exception error) when (error is StoreFormatException || PostgresProvedSources.ShapeError(error))
        {
            PostgresProvedSources.Forget(db);
            throw;
        }

        async Task RequireProofAsync(NpgsqlDataReader reader, uint marker, uint schema, bool first, CancellationToken ct)
        {
            if (!first && !await reader.NextResultAsync(ct) || !await reader.ReadAsync(ct) ||
                reader.GetFieldValue<uint>(0) != marker || reader.GetFieldValue<uint>(1) != schema || !reader.GetBoolean(2))
                throw new StoreFormatException(db.UsesRootScheduleLineage
                    ? "The PostgreSQL schedule lineage source or its definitions are incomplete."
                    : childLedger
                    ? "The child profile requires its source tables in the marker schema."
                    : "Park requires the source tables in the marker schema.");
            if (pinSequencedJournal && !reader.GetBoolean(3))
                throw new StoreFormatException("The installed sequenced journal projection is incomplete.");
        }

        async Task<PinnedRootSource> ReadSourceAsync(NpgsqlDataReader reader, uint marker, CancellationToken ct)
        {
            if (!await reader.ReadAsync(ct) || reader.GetFieldValue<uint>(1) != marker)
                throw new StoreFormatException("The kernel store version marker schema is unreadable.");
            var schema = reader.GetFieldValue<uint>(2);
            if (trusted is null) await RequireProofAsync(reader, marker, schema, first: false, ct);
            if (markRead is not null)
            {
                if (!await reader.NextResultAsync(ct) || !await reader.ReadAsync(ct))
                    throw new StoreFormatException("The qualified root mark source is unreadable.");
                var inbox = reader.GetFieldValue<uint>(2);
                do
                {
                    if (reader.GetFieldValue<uint>(0) != marker || reader.GetFieldValue<uint>(1) != schema || reader.GetFieldValue<uint>(2) != inbox)
                        throw new StoreFormatException("The qualified root mark source changed its physical schema.");
                    if (!reader.IsDBNull(3))
                        markRead.Roots.Add(new(reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetInt32(6), reader.GetString(7)));
                }
                while (await reader.ReadAsync(ct));
                markRead.Source = new(marker, schema, inbox);
                if (markRead.Fence is not null)
                {
                    if (!await reader.NextResultAsync(ct) || !await reader.ReadAsync(ct) ||
                        reader.GetFieldValue<uint>(0) != marker || reader.GetFieldValue<uint>(1) != schema)
                        throw new StoreFormatException("The qualified root mark fence changed its physical schema.");
                    if (!reader.IsDBNull(2)) markRead.FenceTime = reader.GetInt64(2);
                }
            }
            if (!loadIssuer) return new(marker, schema, null);
            if (!await reader.NextResultAsync(ct) || !await reader.ReadAsync(ct))
                throw new StoreFormatException(RootIssuerMissing);
            if (reader.GetFieldValue<uint>(2) != marker)
                throw new StoreFormatException("The kernel store version marker changed its physical table.");
            return new(marker, schema, ReadIssuer(reader), pinInlinePreparation ? reader.GetInt64(3) : null);
        }
    }

    internal override Task<(IReadOnlyList<EfStore.WorkerRoot> Roots, PinnedMarkSource Source, long? FenceTime)> PinMarkBindingsAsync(
        KernelDb db, int? partition, string[] actors, string[] references, IReadOnlyList<PartitionFence>? checkedFences,
        CancellationToken token) => PinRootMarkBindingsAsync(db, partition, actors, references, checkedFences, token);
}
