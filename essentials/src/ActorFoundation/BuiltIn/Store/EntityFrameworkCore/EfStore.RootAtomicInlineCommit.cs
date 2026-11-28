using Microsoft.EntityFrameworkCore.Infrastructure;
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
        if (!TryPrepareSharedInlinePayload(db, cohort, out var payload, out var physical)) return false;
        var commands = SharedInlineStatements("$1", "$2", "$3", "$2", "$3", combined: false);
        await using var batch = new NpgsqlBatch(connection, transaction);
        for (var index = 0; index < commands.Length; index++)
        {
            var command = new NpgsqlBatchCommand(commands[index]);
            command.Parameters.Add(new NpgsqlParameter<string> { NpgsqlDbType = NpgsqlDbType.Jsonb, TypedValue = payload });
            if (index == 0)
            {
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
        await batch.ExecuteNonQueryAsync(token);
        return batch.BatchCommands.Cast<NpgsqlBatchCommand>().All(command => command.RecordsAffected == cohort.Length) &&
            cohort.All(item => item.LeaseRemaining?.Invoke() > TimeSpan.Zero);
    }

    private static bool TryAppendSharedTerminalInline(KernelDb db, OwnedCommand owned, InlineRootCheckpoint[] cohort)
    {
        if (!TryPrepareSharedInlinePayload(db, cohort, out var payload, out var physical)) return false;
        var mappings = db.GetService<IRelationalTypeMappingSource>();
        var payloadParameter = owned.P(mappings.FindMapping(typeof(string))!, payload);
        var marker = owned.P(mappings.FindMapping(typeof(long))!, (long)physical.Marker);
        var table = owned.P(mappings.FindMapping(typeof(long))!, physical.Table);
        var prefix = owned.P(mappings.FindMapping(typeof(string))!, RootStatePrefix(db));
        var useRevision = owned.P(mappings.FindMapping(typeof(bool))!, db.UsesRootInlinePromotion);
        foreach (var statement in SharedInlineStatements(payloadParameter, marker, table, prefix, useRevision, combined: true))
            owned.Statement(statement + " RETURNING 1", Expect.Count, cohort.Length);
        return true;
    }

    private static bool TryPrepareSharedInlinePayload(KernelDb db, InlineRootCheckpoint[] cohort, out string payload,
        out (uint Marker, uint Namespace, long Table) physical)
    {
        var source = db.SharedInlineCommitSource ??
            throw new StoreFormatException("The first-turn checkpoint has no pinned PostgreSQL source.");
        physical = source.Physical;
        var binding = source.Physical;
        payload = "";
        if (binding.Marker != db.RootCommitMarker ||
            cohort.Any(item => item.SharedStart is null || item.Postgres != binding || !(item.LeaseRemaining?.Invoke() > TimeSpan.Zero) ||
                item.JournalRevision != 1 || item.Output is not null || item.Park is not null || item.Job is not null ||
                item.Publications.Count != 0 || item.First.ChildEffects is { Starts.Length: > 0 } or { Inputs.Length: > 0 } or { Notice: not null } or { Cascade: not null } ||
                RootPreparedStarts.Verify(source.Key, item.Scope, new(item.Stage.Reference), item.Issuance) != item.Stage))
            return false;

        payload = Json.Write(cohort.Select(item => new
        {
            tenant = item.Stage.Tenant, reference = item.Stage.Reference, actor = item.Stage.Actor,
            partition = item.Stage.Partition, operation = item.Stage.Operation, fingerprint = item.Stage.Fingerprint,
            deadline = item.Stage.Deadline, receipt_window = item.ReceiptWindow, epoch = item.Epoch, position = item.Position,
            header = item.First.Header, wire = item.First.Wire, journal = item.Journal
        }).ToArray());

        return true;
    }

    private static string[] SharedInlineStatements(string payload, string marker, string table, string prefix, string useRevision,
        bool combined)
    {
        var wanted = $$"""
            SELECT * FROM jsonb_to_recordset({{payload}}::jsonb)
            AS w(tenant text, reference text, actor text, partition integer, operation text, fingerprint text,
                deadline bigint, receipt_window bigint, epoch bigint, position bigint, header text, wire text, journal text)
            """;
        const string transactionId = "pg_catalog.pg_current_xact_id_if_assigned()::xid";
        // The combined command can arrive before the client observes an earlier result set. Require the current
        // transaction to have advanced every partition and created the birth before appending any journal or checkpoint.
        var freshFence = combined ? $"AND p.xmin = {transactionId}" : "";
        var freshBirth = combined ? $"WHERE b.xmin = {transactionId}" : "";
        var currentOwner = $$"""
            JOIN "Partitions" p ON p."Id" = w.partition AND p."Epoch" = w.epoch AND p."Position" >= w.position
            JOIN "Nodes" n ON n."Id" = p."Owner"
            WHERE n."LeaseUntil" > t.now AND w.deadline > t.now {{freshFence}}
            """;
        const string clock = """SELECT floor(extract(epoch FROM clock_timestamp()) * 1000)::bigint AS now""";
        var eligible = $$"""
            SELECT w.*, t.now FROM t CROSS JOIN wanted w
            {{currentOwner}}
            AND pg_catalog.to_regclass('"KernelStoreVersions"')::oid::bigint = {{marker}}
            AND pg_catalog.to_regclass('"FoundationPreparedRootStarts"')::oid::bigint = {{table}}
            """;
        return
        [
            $$"""
            WITH wanted AS MATERIALIZED ({{wanted}}), t AS MATERIALIZED ({{clock}}), eligible AS MATERIALIZED ({{eligible}}), accepted AS (
                INSERT INTO "FoundationRootReceipts" ("Tenant", "Operation", "Reference", "Until")
                SELECT tenant, operation, reference, now + receipt_window FROM eligible
                WHERE (SELECT count(*) FROM eligible) = (SELECT count(*) FROM wanted)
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
            {{freshBirth}}
            ORDER BY w.partition, w.position
            """,
            $$"""
            WITH wanted AS MATERIALIZED ({{wanted}}), t AS MATERIALIZED ({{clock}}), eligible AS (
                SELECT w.*, t.now FROM t CROSS JOIN wanted w
                {{currentOwner}}
            )
            UPDATE "Instances" i SET "FoundationReference" = w.reference, "FoundationTenant" = w.tenant,
                "FoundationHeader" = w.header, "FoundationStateWire" = pg_catalog.decode(w.wire, 'base64'),
                "FoundationWriteRevision" = CASE WHEN {{useRevision}} THEN 1 ELSE NULL END,
                "FoundationTerminalRevision" = 1, "FoundationTerminalAt" = w.now,
                "State" = {{prefix}} || i."State"
            FROM eligible w JOIN "FoundationRootBirths" b ON b."Reference" = w.reference AND b."Actor" = w.actor AND b."Partition" = w.partition
            {{(combined ? $"AND b.xmin = {transactionId}" : "")}}
            WHERE i."Id" = w.actor AND i."Partition" = w.partition AND i."Revision" = 1 AND i."Status" = {{(int)InstanceStatus.Finished}}
                AND i."FoundationReference" IS NULL AND NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = i."Id")
            """
        ];
    }
}
