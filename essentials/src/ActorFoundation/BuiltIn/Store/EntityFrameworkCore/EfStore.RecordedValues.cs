using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private const int RecordedValueInsertBatch = 200;
    private const int RecordedValueExpiryBatch = 200;

    internal sealed record RecordedValuesCheckpoint(WorkerRoot Root, long Revision, IReadOnlyList<Contract.ActorValueRecord> Values)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            // The values belong to the checkpoint that this transaction wrote: they get its end, or the time now while the run goes on.
            var checkpoint = await db.Database.SqlQuery<long?>($"""
                SELECT CASE WHEN "TerminalRevision" = "Revision" THEN "TerminalAt" END AS "Value" FROM "elsa_engine_actor"
                WHERE "Id" = {Root.Actor} AND "Partition" = {Root.Partition} AND "Tenant" = {Root.Tenant} AND "Reference" = {Root.Reference}
                    AND "Revision" = {Revision} AND NOT "Retired"
                """).ToListAsync(token);
            if (checkpoint is not [var endedAt]) return false;
            var recordedAt = endedAt ?? await ReadInlineClockAsync(db, token);

            var ordinal = 0;
            foreach (var batch in Values.Chunk(RecordedValueInsertBatch))
                if (await InsertAsync(db, [.. batch.Select(value => Row(value, ++ordinal, recordedAt))], token) != batch.Length)
                    return false;
            return true;
        }

        private object?[] Row(Contract.ActorValueRecord value, int ordinal, long recordedAt) =>
        [
            Root.Tenant, Root.Reference, Revision, ordinal, (int)value.Kind, value.Key, value.ActivityExecution, recordedAt,
            (int)value.Status, value.Size,
            value is { Payload: not null, RetentionMilliseconds: { } retention } ? checked(recordedAt + retention) : null,
            value.Payload
        ];

        private static Task<int> InsertAsync(KernelDb db, object?[][] rows, CancellationToken token)
        {
            var sql = new StringBuilder("""
                INSERT INTO "elsa_engine_recorded_value" ("Tenant", "Reference", "Revision", "Ordinal", "Kind", "Key", "ActivityExecution",
                    "RecordedAt", "Status", "Size", "ExpiresAt", "Payload") VALUES 
                """);
            var parameters = new List<object?>();
            foreach (var row in rows)
            {
                sql.Append(parameters.Count == 0 ? "(" : ", (");
                for (var column = 0; column < row.Length; column++)
                {
                    if (column > 0) sql.Append(", ");
                    // PostgreSQL cannot take the type of a parameter that is null.
                    if (row[column] is null) sql.Append("NULL");
                    else
                    {
                        sql.Append('{').Append(parameters.Count).Append('}');
                        parameters.Add(row[column]);
                    }
                }
                sql.Append(')');
            }
            return db.Database.ExecuteSqlInterpolatedAsync(FormattableStringFactory.Create(sql.ToString(), [.. parameters]), token);
        }
    }

    private sealed record RecordedValueRow(long Revision, int Ordinal, int Kind, string Key, long RecordedAt, int Status, int Size);
    private sealed record RecordedPayloadRow(int Status, byte[]? Payload);

    internal async Task<IReadOnlyList<Contract.ActorRecordedValue>> ListRecordedValuesAsync(string tenant, string reference,
        string activityExecution, CancellationToken token)
    {
        await using var db = create();
        await using var transaction = await RecordedValueStatements.For(db).BeginOperationAsync(db, writes: false, token);
        var now = await ReadInlineClockAsync(db, token);
        var rows = await db.Database.SqlQuery<RecordedValueRow>($"""
            SELECT "Revision", "Ordinal", "Kind", "Key", "RecordedAt", "Size",
                CASE WHEN "ExpiresAt" <= {now} THEN {(int)Contract.ActorRecordedValueStatus.Expired} ELSE "Status" END AS "Status"
            FROM "elsa_engine_recorded_value"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "ActivityExecution" = {activityExecution}
            ORDER BY "Revision", "Ordinal"
            """).ToListAsync(token);
        return [.. rows.Select(row => new Contract.ActorRecordedValue(row.Revision, row.Ordinal, (Contract.ActorRecordedValueKind)row.Kind,
            row.Key, activityExecution, row.RecordedAt, (Contract.ActorRecordedValueStatus)row.Status, row.Size))];
    }

    internal async Task<Contract.ActorRecordedValuePayload?> ReadRecordedValueAsync(string tenant, string reference, string activityExecution,
        long revision, int ordinal, string subject, string correlation, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlation);

        await using var db = create();
        var statements = RecordedValueStatements.For(db);
        await using var transaction = await statements.BeginOperationAsync(db, writes: true, token);
        var now = await ReadInlineClockAsync(db, token);
        FormattableString query = $"""
            SELECT CASE WHEN "ExpiresAt" <= {now} THEN {(int)Contract.ActorRecordedValueStatus.Expired} ELSE "Status" END AS "Status",
                CASE WHEN "ExpiresAt" <= {now} THEN NULL ELSE "Payload" END AS "Payload"
            FROM "elsa_engine_recorded_value"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
                AND "ActivityExecution" = {activityExecution}
            """;
        var rows = await db.Database.SqlQuery<RecordedPayloadRow>(
            FormattableStringFactory.Create(query.Format + statements.HoldRows, query.GetArguments())).ToListAsync(token);
        if (rows is not [var row]) return null;

        var status = (Contract.ActorRecordedValueStatus)row.Status;
        if (status != Contract.ActorRecordedValueStatus.Recorded) return new(status, null);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_recorded_value_read" ("Id", "Tenant", "Reference", "Revision", "Ordinal", "ReadAt", "Subject", "Correlation")
            VALUES ({Guid.NewGuid().ToString("N")}, {tenant}, {reference}, {revision}, {ordinal}, {now}, {subject}, {correlation})
            """, token);
        await transaction!.CommitAsync(token);
        return new(status, row.Payload);
    }

    internal async Task<bool> EraseRecordedValueAsync(string tenant, string reference, string activityExecution, long revision, int ordinal,
        CancellationToken token)
    {
        await using var db = create();
        await using var transaction = await RecordedValueStatements.For(db).BeginOperationAsync(db, writes: true, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_recorded_value" SET "Status" = {(int)Contract.ActorRecordedValueStatus.Erased}, "ExpiresAt" = NULL, "Payload" = NULL
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
                AND "ActivityExecution" = {activityExecution} AND "Payload" IS NOT NULL
            """, token);
        var found = await db.Database.SqlQuery<int>($"""
            SELECT count(*) AS "Value" FROM "elsa_engine_recorded_value"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
                AND "ActivityExecution" = {activityExecution}
            """).SingleAsync(token);
        await transaction!.CommitAsync(token);
        return found == 1;
    }

    internal async Task<int> ExpireRecordedValuesAsync(string tenant, CancellationToken token)
    {
        await using var db = create();
        var statements = RecordedValueStatements.For(db);
        await using var transaction = await statements.BeginOperationAsync(db, writes: true, token);
        var now = await ReadInlineClockAsync(db, token);
        FormattableString due = $"""
            UPDATE "elsa_engine_recorded_value" SET "Status" = {(int)Contract.ActorRecordedValueStatus.Expired}, "ExpiresAt" = NULL, "Payload" = NULL
            WHERE ("Tenant", "Reference", "Revision", "Ordinal") IN (
                SELECT "Tenant", "Reference", "Revision", "Ordinal" FROM "elsa_engine_recorded_value"
                WHERE "Tenant" = {tenant} AND "ExpiresAt" <= {now}
                ORDER BY "ExpiresAt" LIMIT {RecordedValueExpiryBatch}
            """;
        var expired = await db.Database.ExecuteSqlInterpolatedAsync(
            FormattableStringFactory.Create(due.Format + statements.ClaimRows + ")", due.GetArguments()), token);
        await transaction!.CommitAsync(token);
        return expired;
    }
}
