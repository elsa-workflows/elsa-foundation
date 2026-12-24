using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private const string RecordedValues = "RecordedValues";
    private const string RecordedValueReads = "RecordedValueReads";
    private const string RecordedValueExpiry = "IX_RecordedValues_Expiry";
    private const string RecordedValueReadIndex = "IX_RecordedValueReads_Value";
    private const string RecordedValueKey = """
        "Tenant", "Reference", "Revision", "Ordinal"
        """;
    private const int RecordedValueInsertBatch = 200;
    private const int RecordedValueExpiryBatch = 200;

    private static IEnumerable<SqliteDefinition> SqliteRecordedValueDefinitions()
    {
        yield return Table(RecordedValues, RecordedValueColumns("TEXT", "INTEGER", "BLOB"));
        yield return Table(RecordedValueReads, RecordedValueReadColumns("TEXT", "INTEGER"));
        yield return Index(RecordedValueReadIndex, RecordedValueReads, $"({RecordedValueKey})");
        yield return Index(RecordedValueExpiry, RecordedValues, """("Tenant", "ExpiresAt") WHERE "ExpiresAt" IS NOT NULL""");
    }

    // The payload is the last column, so a list that does not select it never reads past the row's short columns.
    private static string RecordedValueColumns(string text, string number, string binary) => $"""
        "Tenant" {text} NOT NULL, "Reference" {text} NOT NULL,
        "Revision" {number} NOT NULL CHECK ("Revision" > 0),
        "Ordinal" integer NOT NULL CHECK ("Ordinal" > 0),
        "Kind" integer NOT NULL, "Key" {text} NOT NULL, "ActivityExecution" {text} NOT NULL,
        "RecordedAt" {number} NOT NULL, "Status" integer NOT NULL, "Size" integer NOT NULL,
        "ExpiresAt" {number}, "Payload" {binary},
        PRIMARY KEY ({RecordedValueKey}),
        FOREIGN KEY ("Tenant", "Reference") REFERENCES "FoundationWorkflowHistory" ("Tenant", "Reference") ON DELETE CASCADE
        """;

    private static string RecordedValueReadColumns(string text, string number) => $"""
        "Id" {text} PRIMARY KEY NOT NULL, "Tenant" {text} NOT NULL, "Reference" {text} NOT NULL,
        "Revision" {number} NOT NULL, "Ordinal" integer NOT NULL, "ReadAt" {number} NOT NULL,
        "Subject" {text} NOT NULL, "Correlation" {text} NOT NULL,
        FOREIGN KEY ({RecordedValueKey}) REFERENCES "{RecordedValues}" ({RecordedValueKey}) ON DELETE CASCADE
        """;

    private static Task InstallPostgresRecordedValuesAsync(KernelDb db, CancellationToken token)
    {
        const string text = """text COLLATE "C" """;
        return db.Database.ExecuteSqlRawAsync($"""
            CREATE TABLE "{RecordedValues}" ({RecordedValueColumns(text, "bigint", "bytea")});
            CREATE TABLE "{RecordedValueReads}" ({RecordedValueReadColumns(text, "bigint")});
            CREATE INDEX "{RecordedValueReadIndex}" ON "{RecordedValueReads}" ({RecordedValueKey});
            CREATE INDEX "{RecordedValueExpiry}" ON "{RecordedValues}" ("Tenant", "ExpiresAt") WHERE "ExpiresAt" IS NOT NULL
            """, token);
    }

    private static async Task RequirePostgresRecordedValuesAsync(KernelDb db, CancellationToken token)
    {
        if (db.UsesMigrations) return;
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT (to_regclass('"RecordedValues"') IS NOT NULL AND to_regclass('"RecordedValueReads"') IS NOT NULL) AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("The recorded value tables are missing in the installed root schema.");
    }

    internal sealed record RecordedValuesCheckpoint(WorkerRoot Root, long Revision, IReadOnlyList<Contract.ActorValueRecord> Values)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            if (!db.UsesRecordedValues) return false;

            var committedAt = await db.Database.SqlQuery<long?>($"""
                SELECT history."UpdatedAt" AS "Value"
                FROM "FoundationWorkflowHistory" history
                JOIN "Instances" i ON i."FoundationTenant" = history."Tenant" AND i."FoundationReference" = history."Reference"
                WHERE history."Tenant" = {Root.Tenant} AND history."Reference" = {Root.Reference}
                    AND history."Revision" = {Revision} AND i."Revision" = {Revision}
                    AND i."Id" = {Root.Actor} AND i."Partition" = {Root.Partition} AND NOT i."Retired"
                """).SingleOrDefaultAsync(token);
            if (committedAt is not { } recordedAt) return false;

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
                INSERT INTO "RecordedValues" ("Tenant", "Reference", "Revision", "Ordinal", "Kind", "Key", "ActivityExecution",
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
        if (!db.UsesRecordedValues) return [];
        await using var transaction = await RecordedValueStatements.For(db).BeginOperationAsync(db, writes: false, token);
        var now = await ReadInlineClockAsync(db, token);
        var rows = await db.Database.SqlQuery<RecordedValueRow>($"""
            SELECT "Revision", "Ordinal", "Kind", "Key", "RecordedAt", "Size",
                CASE WHEN "ExpiresAt" <= {now} THEN {(int)Contract.ActorRecordedValueStatus.Expired} ELSE "Status" END AS "Status"
            FROM "RecordedValues"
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
        if (!db.UsesRecordedValues) return null;
        var statements = RecordedValueStatements.For(db);
        await using var transaction = await statements.BeginOperationAsync(db, writes: true, token);
        var now = await ReadInlineClockAsync(db, token);
        FormattableString query = $"""
            SELECT CASE WHEN "ExpiresAt" <= {now} THEN {(int)Contract.ActorRecordedValueStatus.Expired} ELSE "Status" END AS "Status",
                CASE WHEN "ExpiresAt" <= {now} THEN NULL ELSE "Payload" END AS "Payload"
            FROM "RecordedValues"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
                AND "ActivityExecution" = {activityExecution}
            """;
        var rows = await db.Database.SqlQuery<RecordedPayloadRow>(
            FormattableStringFactory.Create(query.Format + statements.HoldRows, query.GetArguments())).ToListAsync(token);
        if (rows is not [var row]) return null;

        var status = (Contract.ActorRecordedValueStatus)row.Status;
        if (status != Contract.ActorRecordedValueStatus.Recorded) return new(status, null);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "RecordedValueReads" ("Id", "Tenant", "Reference", "Revision", "Ordinal", "ReadAt", "Subject", "Correlation")
            VALUES ({Guid.NewGuid().ToString("N")}, {tenant}, {reference}, {revision}, {ordinal}, {now}, {subject}, {correlation})
            """, token);
        await transaction!.CommitAsync(token);
        return new(status, row.Payload);
    }

    internal async Task<bool> EraseRecordedValueAsync(string tenant, string reference, string activityExecution, long revision, int ordinal,
        CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRecordedValues) return false;
        await using var transaction = await RecordedValueStatements.For(db).BeginOperationAsync(db, writes: true, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "RecordedValues" SET "Status" = {(int)Contract.ActorRecordedValueStatus.Erased}, "ExpiresAt" = NULL, "Payload" = NULL
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
                AND "ActivityExecution" = {activityExecution} AND "Payload" IS NOT NULL
            """, token);
        var found = await db.Database.SqlQuery<int>($"""
            SELECT count(*) AS "Value" FROM "RecordedValues"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
                AND "ActivityExecution" = {activityExecution}
            """).SingleAsync(token);
        await transaction!.CommitAsync(token);
        return found == 1;
    }

    internal async Task<int> ExpireRecordedValuesAsync(string tenant, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRecordedValues) return 0;
        var statements = RecordedValueStatements.For(db);
        await using var transaction = await statements.BeginOperationAsync(db, writes: true, token);
        var now = await ReadInlineClockAsync(db, token);
        FormattableString due = $"""
            UPDATE "RecordedValues" SET "Status" = {(int)Contract.ActorRecordedValueStatus.Expired}, "ExpiresAt" = NULL, "Payload" = NULL
            WHERE ("Tenant", "Reference", "Revision", "Ordinal") IN (
                SELECT "Tenant", "Reference", "Revision", "Ordinal" FROM "RecordedValues"
                WHERE "Tenant" = {tenant} AND "ExpiresAt" <= {now}
                ORDER BY "ExpiresAt" LIMIT {RecordedValueExpiryBatch}
            """;
        var expired = await db.Database.ExecuteSqlInterpolatedAsync(
            FormattableStringFactory.Create(due.Format + statements.ClaimRows + ")", due.GetArguments()), token);
        await transaction!.CommitAsync(token);
        return expired;
    }
}
