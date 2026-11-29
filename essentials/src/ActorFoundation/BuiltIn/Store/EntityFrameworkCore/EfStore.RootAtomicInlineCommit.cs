using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private static async Task<bool> BindSharedTerminalInlineAsync(KernelDb db, InlineRootCheckpoint[] cohort, CancellationToken token)
    {
        if (db.Database.CurrentTransaction?.GetDbTransaction() is not NpgsqlTransaction { Connection: { } connection } transaction)
            throw new StoreFormatException("The first-turn checkpoint requires a shared PostgreSQL transaction.");
        var source = db.SharedInlineCommitSource ??
            throw new StoreFormatException("The first-turn checkpoint has no pinned PostgreSQL source.");
        var physical = source.Physical;
        if (physical.Marker != db.RootCommitMarker ||
            cohort.Any(item => item.SharedStart is null || item.Postgres != physical || item.LeaseRemaining?.Invoke() <= TimeSpan.Zero ||
                item.JournalRevision != 1 || item.Output is not null || item.Park is not null || item.Job is not null ||
                item.Publications.Count != 0 || item.First.ChildEffects is { Starts.Length: > 0 } or { Inputs.Length: > 0 } or { Notice: not null } or { Cascade: not null } ||
                RootPreparedStarts.Verify(source.Key, item.Scope, new(item.Stage.Reference), item.Issuance) != item.Stage))
            return false;

        var payload = Json.Write(cohort.Select(item => new
        {
            tenant = item.Stage.Tenant, reference = item.Stage.Reference, actor = item.Stage.Actor,
            partition = item.Stage.Partition, operation = item.Stage.Operation, fingerprint = item.Stage.Fingerprint,
            deadline = item.Stage.Deadline, receipt_window = item.ReceiptWindow, epoch = item.Epoch, position = item.Position,
            header = item.First.Header, wire = item.First.Wire, journal = item.Journal
        }).ToArray());

        // The ordinary owned writer has locked and advanced the exact fences and staged the instance rows.
        // Send the ordered statements together while retaining the issuer proof and owner fence through the outer commit.
        const string wanted = """
            SELECT * FROM jsonb_to_recordset($1::jsonb)
            AS w(tenant text, reference text, actor text, partition integer, operation text, fingerprint text,
                deadline bigint, receipt_window bigint, epoch bigint, position bigint, header text, wire text, journal text)
            """;
        const string currentOwner = """
            JOIN "Partitions" p ON p."Id" = w.partition AND p."Epoch" = w.epoch AND p."Position" >= w.position
            JOIN "Nodes" n ON n."Id" = p."Owner"
            WHERE n."LeaseUntil" > t.now AND w.deadline > t.now
            """;
        const string clock = """SELECT floor(extract(epoch FROM clock_timestamp()) * 1000)::bigint AS now""";
        var commands = new[]
        {
            $$"""
            WITH wanted AS MATERIALIZED ({{wanted}}), t AS MATERIALIZED ({{clock}}), accepted AS (
                INSERT INTO "FoundationRootReceipts" ("Tenant", "Operation", "Reference", "Until")
                SELECT w.tenant, w.operation, w.reference, t.now + w.receipt_window FROM t CROSS JOIN wanted w
                {{currentOwner}}
                AND pg_catalog.to_regclass('"KernelStoreVersions"')::oid::bigint = $2
                AND pg_catalog.to_regclass('"FoundationPreparedRootStarts"')::oid::bigint = $3
                ON CONFLICT ("Tenant", "Operation") DO UPDATE SET "Reference" = EXCLUDED."Reference", "Until" = EXCLUDED."Until"
                    WHERE "FoundationRootReceipts"."Until" < (SELECT now FROM t)
                RETURNING "Tenant", "Operation", "Reference"
            )
            INSERT INTO "FoundationRootBirths" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
            SELECT w.tenant, w.reference, w.actor, w.partition, 1, 'root:' || w.actor, w.fingerprint
            FROM wanted w JOIN accepted a ON a."Tenant" = w.tenant AND a."Operation" = w.operation AND a."Reference" = w.reference
            """,
            $$"""
            WITH wanted AS MATERIALIZED ({{wanted}})
            INSERT INTO "Journal" ("Partition", "Position", "Instance", "Revision", "Entries")
            SELECT w.partition, w.position, w.actor, 1, w.journal FROM wanted w
            JOIN "FoundationRootBirths" b ON b."Reference" = w.reference AND b."Actor" = w.actor AND b."Partition" = w.partition
            ORDER BY w.partition, w.position
            """,
            $$"""
            WITH wanted AS MATERIALIZED ({{wanted}}), t AS MATERIALIZED ({{clock}}), eligible AS (
                SELECT w.*, t.now FROM t CROSS JOIN wanted w
                {{currentOwner}}
            )
            UPDATE "Instances" i SET "FoundationReference" = w.reference, "FoundationTenant" = w.tenant,
                "FoundationHeader" = w.header, "FoundationStateWire" = pg_catalog.decode(w.wire, 'base64'),
                "FoundationWriteRevision" = CASE WHEN $3 THEN 1 ELSE NULL END,
                "FoundationTerminalRevision" = 1, "FoundationTerminalAt" = w.now,
                "State" = $2 || i."State"
            FROM eligible w JOIN "FoundationRootBirths" b ON b."Reference" = w.reference AND b."Actor" = w.actor AND b."Partition" = w.partition
            WHERE i."Id" = w.actor AND i."Partition" = w.partition AND i."Revision" = 1 AND i."Status" = {{(int)InstanceStatus.Finished}}
                AND i."FoundationReference" IS NULL AND NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = i."Id")
            """
        };

        await using var batch = new NpgsqlBatch(connection, transaction);
        for (var index = 0; index < commands.Length; index++)
        {
            var command = new NpgsqlBatchCommand(commands[index]);
            command.Parameters.Add(new NpgsqlParameter<string> { NpgsqlDbType = NpgsqlDbType.Jsonb, TypedValue = payload });
            if (index == 0)
            {
                // Recheck the relation identities at the write edge because schema renames can redirect name resolution.
                command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = physical.Marker });
                command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = physical.Table });
            }
            if (index == commands.Length - 1)
            {
                command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = RootStatePrefix(db) });
                command.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = db.UsesRootInlinePromotion });
            }
            batch.BatchCommands.Add(command);
        }
        if (db.UsesRootPlaybackDescendants && !AsyncPostgresPlayback)
        {
            // The actor append is complete. Validate it while the Runtime side has yet to acquire
            // the shared retention ordinal row, and restore the constraint's initial mode.
            batch.BatchCommands.Add(new($"""SET CONSTRAINTS "{PlaybackScopeGuard}" IMMEDIATE"""));
            batch.BatchCommands.Add(new($"""SET CONSTRAINTS "{PlaybackScopeGuard}" DEFERRED"""));
        }
        await batch.ExecuteNonQueryAsync(token);
        return batch.BatchCommands.Cast<NpgsqlBatchCommand>().Take(commands.Length).All(command => command.RecordsAffected == cohort.Length) &&
            cohort.All(item => item.LeaseRemaining?.Invoke() > TimeSpan.Zero);
    }
}
