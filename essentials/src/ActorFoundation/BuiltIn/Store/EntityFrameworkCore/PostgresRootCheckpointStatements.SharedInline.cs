using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootCheckpointStatements
{
    // Binds the first turns of one shared commit: each ended, or waits on a timer the owned writer has inserted.
    internal override async Task<bool> BindSharedInlineAsync(KernelDb db, EfStore.InlineRootCheckpoint[] cohort, CancellationToken token)
    {
        if (db.Database.CurrentTransaction?.GetDbTransaction() is not NpgsqlTransaction { Connection: { } connection } transaction)
            throw new StoreFormatException("The first-turn checkpoint requires a shared PostgreSQL transaction.");
        var source = db.SharedInlineCommitSource ??
            throw new StoreFormatException("The first-turn checkpoint has no pinned PostgreSQL source.");
        var physical = source.Physical;
        // The start deadline was issued from this host's clock, so it is checked against this host's clock. Comparing it
        // with the database clock would refuse every start when the two clocks are further apart than the budget.
        var issuedClock = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (physical.Marker != db.RootCommitMarker ||
            cohort.Any(item => item.SharedStart is null || item.Postgres != physical || item.LeaseRemaining?.Invoke() <= TimeSpan.Zero ||
                item.Stage.Deadline <= issuedClock ||
                item.JournalRevision != 1 || item.First.Row.Status is not (InstanceStatus.Finished or InstanceStatus.Running) || item.Output is not null || item.Park is not null || item.Job is not null ||
                item.Publications.Count != 0 || item.First.ChildEffects is { Starts.Length: > 0 } or { Inputs.Length: > 0 } or { Notice: not null } or { Cascade: not null } ||
                RootPreparedStarts.Verify(source.Key, item.Scope, new(item.Stage.Reference), item.Issuance) != item.Stage))
            return false;

        // The ordinary owned writer has locked and advanced the exact fences and staged the instance rows.
        // Each ordered effect receives only its own fields. History travels once, and state uses native bytea.
        const string admission = """
            SELECT * FROM unnest($1::text[], $2::text[], $3::text[], $4::integer[], $5::text[], $6::text[],
                $7::bigint[], $8::bigint[], $9::bigint[], $10::bigint[], $13::text[])
            AS w(tenant, reference, actor, partition, operation, fingerprint, deadline, receipt_window, epoch, position, executable)
            """;
        const string journal = """
            SELECT * FROM unnest($1::integer[], $2::bigint[], $3::text[], $4::text[], $5::text[])
            AS w(partition, position, actor, reference, journal)
            """;
        const string checkpoint = """
            SELECT * FROM unnest($1::text[], $2::text[], $3::text[], $4::integer[], $5::bigint[], $6::bigint[],
                $7::bigint[], $8::text[], $9::bytea[], $12::integer[])
            AS w(tenant, reference, actor, partition, deadline, epoch, position, header, wire, status)
            """;
        const string currentOwner = """
            JOIN "Partitions" p ON p."Id" = w.partition AND p."Epoch" = w.epoch AND p."Position" >= w.position
            JOIN "Nodes" n ON n."Id" = p."Owner"
            WHERE n."LeaseUntil" > t.now
            """;
        const string clock = """SELECT floor(extract(epoch FROM clock_timestamp()) * 1000)::bigint AS now""";
        var commands = new[]
        {
            $$"""
            WITH wanted AS MATERIALIZED ({{admission}}), t AS MATERIALIZED ({{clock}}), accepted AS (
                INSERT INTO "FoundationRootReceipts" ("Tenant", "Operation", "Reference", "Until")
                SELECT w.tenant, w.operation, w.reference, t.now + w.receipt_window FROM t CROSS JOIN wanted w
                {{currentOwner}}
                AND pg_catalog.to_regclass('"KernelStoreVersions"')::oid::bigint = $11
                AND pg_catalog.to_regclass('"FoundationPreparedRootStarts"')::oid::bigint = $12
                ON CONFLICT ("Tenant", "Operation") DO UPDATE SET "Reference" = EXCLUDED."Reference", "Until" = EXCLUDED."Until"
                    WHERE "FoundationRootReceipts"."Until" < (SELECT now FROM t)
                RETURNING "Tenant", "Operation", "Reference"
            )
            INSERT INTO "FoundationRootBirths" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint", "Executable")
            SELECT w.tenant, w.reference, w.actor, w.partition, 1, 'root:' || w.actor, w.fingerprint, w.executable
            FROM wanted w JOIN accepted a ON a."Tenant" = w.tenant AND a."Operation" = w.operation AND a."Reference" = w.reference
            """,
            $$"""
            WITH wanted AS MATERIALIZED ({{journal}})
            INSERT INTO "Journal" ("Partition", "Position", "Instance", "Revision", "Entries")
            SELECT w.partition, w.position, w.actor, 1, w.journal FROM wanted w
            JOIN "FoundationRootBirths" b ON b."Reference" = w.reference AND b."Actor" = w.actor AND b."Partition" = w.partition
            ORDER BY w.partition, w.position
            """,
            $$"""
            WITH wanted AS MATERIALIZED ({{checkpoint}}), t AS MATERIALIZED ({{clock}}), eligible AS (
                SELECT w.*, t.now FROM t CROSS JOIN wanted w
                {{currentOwner}}
            )
            UPDATE "Instances" i SET "FoundationReference" = w.reference, "FoundationTenant" = w.tenant,
                "FoundationHeader" = w.header, "FoundationStateWire" = w.wire,
                "FoundationWriteRevision" = CASE WHEN $11 THEN 1 ELSE NULL END,
                "FoundationTerminalRevision" = CASE WHEN w.status = {{(int)InstanceStatus.Finished}} THEN 1 END,
                "FoundationTerminalAt" = CASE WHEN w.status = {{(int)InstanceStatus.Finished}} THEN w.now END,
                "State" = $10 || i."State"
            FROM eligible w JOIN "FoundationRootBirths" b ON b."Reference" = w.reference AND b."Actor" = w.actor AND b."Partition" = w.partition
            WHERE i."Id" = w.actor AND i."Partition" = w.partition AND i."Revision" = 1 AND i."Status" = w.status
                AND i."FoundationReference" IS NULL AND NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = i."Id")
            """
        };

        await using var batch = new NpgsqlBatch(connection, transaction);
        // The three statements take their rows as arrays and seek by key. They run with generic plans, which matters
        // once they are prepared. The transaction is the Runtime store's, so the setting it had is put back after them.
        batch.BatchCommands.Add(new(
            "SELECT pg_catalog.set_config('elsa_kernel.plan_cache_mode', pg_catalog.current_setting('plan_cache_mode'), true)"));
        batch.BatchCommands.Add(new("SELECT " + PostgresRootAdmissionStatements.GenericPlans));
        var admit = new NpgsqlBatchCommand(commands[0]);
        admit.Parameters.AddRange((NpgsqlParameter[])[
            Column(NpgsqlDbType.Text, item => item.Stage.Tenant),
            Column(NpgsqlDbType.Text, item => item.Stage.Reference),
            Column(NpgsqlDbType.Text, item => item.Stage.Actor),
            Column(NpgsqlDbType.Integer, item => item.Stage.Partition),
            Column(NpgsqlDbType.Text, item => item.Stage.Operation),
            Column(NpgsqlDbType.Text, item => item.Stage.Fingerprint),
            Column(NpgsqlDbType.Bigint, item => item.Stage.Deadline),
            Column(NpgsqlDbType.Bigint, item => item.ReceiptWindow),
            Column(NpgsqlDbType.Bigint, item => item.Epoch),
            Column(NpgsqlDbType.Bigint, item => item.Position),
            // Recheck relation identities at the write edge because schema renames can redirect name resolution.
            new NpgsqlParameter<long> { TypedValue = physical.Marker },
            new NpgsqlParameter<long> { TypedValue = physical.Table },
            Column(NpgsqlDbType.Text, item => StartLabels.Executable(item.First.Creator.Start))
        ]);
        batch.BatchCommands.Add(admit);

        var append = new NpgsqlBatchCommand(commands[1]);
        append.Parameters.AddRange((NpgsqlParameter[])[
            Column(NpgsqlDbType.Integer, item => item.Stage.Partition),
            Column(NpgsqlDbType.Bigint, item => item.Position),
            Column(NpgsqlDbType.Text, item => item.Stage.Actor),
            Column(NpgsqlDbType.Text, item => item.Stage.Reference),
            Column(NpgsqlDbType.Text, item => item.Journal)
        ]);
        batch.BatchCommands.Add(append);

        var bind = new NpgsqlBatchCommand(commands[2]);
        bind.Parameters.AddRange((NpgsqlParameter[])[
            Column(NpgsqlDbType.Text, item => item.Stage.Tenant),
            Column(NpgsqlDbType.Text, item => item.Stage.Reference),
            Column(NpgsqlDbType.Text, item => item.Stage.Actor),
            Column(NpgsqlDbType.Integer, item => item.Stage.Partition),
            Column(NpgsqlDbType.Bigint, item => item.Stage.Deadline),
            Column(NpgsqlDbType.Bigint, item => item.Epoch),
            Column(NpgsqlDbType.Bigint, item => item.Position),
            Column(NpgsqlDbType.Text, item => item.First.Header),
            Column(NpgsqlDbType.Bytea, item => item.First.Wire),
            new NpgsqlParameter<string> { TypedValue = EfStore.RootStatePrefix(db) },
            new NpgsqlParameter<bool> { TypedValue = db.UsesRootInlinePromotion },
            // Finished, or Running for a start that waits on its timer. The mark of an ended root follows from it.
            Column(NpgsqlDbType.Integer, item => (int)item.First.Row.Status)
        ]);
        batch.BatchCommands.Add(bind);
        if (EfStore.WritesRootList(db))
        {
            // The bound roots' list and history rows, with what the list keeps of the headers read here.
            var headers = cohort.Select(item => EfStore.ReadRootListHeader(item.First.Header)).ToArray();
            var list = new NpgsqlBatchCommand(PostgresRootListStatements.RootListRows(db, """
                (SELECT * FROM unnest($1::text[], $2::text[], $3::text[], $4::bytea[], $5::bytea[])
                    AS w("vId", "vType", "vLabels", "vDefinitionKey", "vCorrelationKey")) w
                """));
            list.Parameters.AddRange((NpgsqlParameter[])[Column(NpgsqlDbType.Text, item => item.Stage.Actor),
                Array(NpgsqlDbType.Text, headers.Select(header => header.Type)), Array(NpgsqlDbType.Text, headers.Select(header => header.Labels)),
                Array(NpgsqlDbType.Bytea, headers.Select(header => header.DefinitionKey)), Array(NpgsqlDbType.Bytea, headers.Select(header => header.CorrelationKey))]);
            batch.BatchCommands.Add(list);
        }
        if (db.UsesRootSequencedJournal)
        {
            // The appended rows' sequenced journal ranges, from the entry counts counted here.
            var ranges = new NpgsqlBatchCommand(EfStore.SequencedJournalRanges("""
                (SELECT * FROM unnest($1::integer[], $2::bigint[], $3::bigint[]) AS r("vPartition", "vPosition", "vCount")) r
                """, EfStore.PostgresJournalClock));
            ranges.Parameters.AddRange((NpgsqlParameter[])[
                Column(NpgsqlDbType.Integer, item => item.Stage.Partition),
                Column(NpgsqlDbType.Bigint, item => item.Position),
                Column(NpgsqlDbType.Bigint, item => EfStore.SequencedJournalEntryCount(item.Journal))
            ]);
            batch.BatchCommands.Add(ranges);
            if (db.UsesRootPlayback)
            {
                // Then the appended rows' Playback rows, classified here.
                var classified = cohort.Select(item => EfStore.ClassifyPlayback(item.Stage.Partition, item.Position, item.Journal, sqlite: false)).ToArray();
                var candidates = classified.SelectMany(row => row.Candidates).ToArray();
                const string candidateSource = """
                    (SELECT * FROM unnest($1::integer[], $2::bigint[], $3::integer[], $4::text[], $5::text[], $6::text[])
                        AS f("vPartition", "vPosition", "vSlot", "vActivity", "vObservation", "vParent")) f
                    """;
                if (candidates.Length != 0)
                {
                    NpgsqlParameter[] Candidates() => [
                        Array(NpgsqlDbType.Integer, candidates.Select(c => c.Partition)), Array(NpgsqlDbType.Bigint, candidates.Select(c => c.Position)),
                        Array(NpgsqlDbType.Integer, candidates.Select(c => c.Slot)), Array(NpgsqlDbType.Text, candidates.Select(c => c.Activity)),
                        Array(NpgsqlDbType.Text, candidates.Select(c => c.Observation)), Array(NpgsqlDbType.Text, candidates.Select(c => c.Parent))];
                    var rows = new NpgsqlBatchCommand(EfStore.PlaybackRows(candidateSource, bounded: db.UsesRootPlaybackDescendants));
                    rows.Parameters.AddRange(Candidates());
                    batch.BatchCommands.Add(rows);
                    if (db.UsesRootPlaybackDescendants)
                    {
                        var scopes = new NpgsqlBatchCommand(EfStore.PlaybackScopeRowsFromWriter(candidateSource));
                        scopes.Parameters.AddRange(Candidates());
                        batch.BatchCommands.Add(scopes);
                    }
                }
                var invalid = classified.Where(row => row.Invalid is not null).Select(row => row.Invalid!).ToArray();
                if (invalid.Length != 0)
                {
                    var marks = new NpgsqlBatchCommand(EfStore.PlaybackInvalidMarks("""
                        (SELECT * FROM unnest($1::integer[], $2::bigint[], $3::integer[]) AS i("vPartition", "vPosition", "vSlot")) i
                        """));
                    marks.Parameters.AddRange((NpgsqlParameter[])[Array(NpgsqlDbType.Integer, invalid.Select(i => i.Partition)),
                        Array(NpgsqlDbType.Bigint, invalid.Select(i => i.Position)), Array(NpgsqlDbType.Integer, invalid.Select(i => i.Slot))]);
                    batch.BatchCommands.Add(marks);
                }
            }
        }
        batch.BatchCommands.Add(new(
            "SELECT pg_catalog.set_config('plan_cache_mode', pg_catalog.current_setting('elsa_kernel.plan_cache_mode'), true)"));
        // The batch is not prepared here. The connection prepares it when the host's connection string asks for
        // prepared statements, as it does for every other statement. Preparing these three alone, on a connection that
        // prepares nothing else, was measured as a loss: Npgsql then resets the session with seven statements where it
        // sent one, on every return to the pool, and the pin's validation takes longer to plan than these three save.
        try { await batch.ExecuteNonQueryAsync(token); }
        catch (Exception error) when (PostgresProvedSources.ShapeError(error))
        {
            // A missing table, column or function: the next pinned transaction takes the catalog proof again.
            PostgresProvedSources.Forget(db);
            throw;
        }
        return batch.BatchCommands.Cast<NpgsqlBatchCommand>().Skip(2).Take(commands.Length).All(command => command.RecordsAffected == cohort.Length) &&
            cohort.All(item => item.LeaseRemaining?.Invoke() > TimeSpan.Zero);

        NpgsqlParameter Column<T>(NpgsqlDbType type, Func<EfStore.InlineRootCheckpoint, T> select) =>
            new NpgsqlParameter<T[]> { NpgsqlDbType = NpgsqlDbType.Array | type, TypedValue = cohort.Select(select).ToArray() };

        static NpgsqlParameter Array<T>(NpgsqlDbType type, IEnumerable<T> values) =>
            new NpgsqlParameter<T[]> { NpgsqlDbType = NpgsqlDbType.Array | type, TypedValue = values.ToArray() };
    }
}
