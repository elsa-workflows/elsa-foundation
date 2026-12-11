using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private const string AssignmentOccurrences = "FoundationAssignmentOccurrences";
    private const string AssignmentPayloads = "FoundationAssignmentPayloads";
    private const string AssignmentPayloadReads = "FoundationAssignmentPayloadReads";
    private const string AssignmentExpiry = "IX_FoundationAssignmentPayloads_Expiry";
    private const string AssignmentKey = """
        "Tenant", "Reference", "Revision", "Ordinal"
        """;
    private const string AssignmentAuditOccurrence = "IX_FoundationAssignmentPayloadReads_Occurrence";
    private const int AssignmentPageLimit = 200;

    internal bool SupportsAssignmentCapture()
    {
        using var db = create();
        return db.UsesRootAssignmentCapture;
    }

    private static IEnumerable<SqliteDefinition> SqliteAssignmentDefinitions()
    {
        yield return Table(AssignmentOccurrences, AssignmentOccurrenceColumns("TEXT", "INTEGER"));
        yield return Table(AssignmentPayloads, AssignmentPayloadColumns("TEXT", "INTEGER", "BLOB"));
        yield return Table(AssignmentPayloadReads, AssignmentReadColumns("TEXT", "INTEGER"));
        yield return Index(AssignmentAuditOccurrence, AssignmentPayloadReads, $"({AssignmentKey})");
        yield return Index(AssignmentExpiry, AssignmentPayloads, """
            ("Tenant", "ExpiresAt", "Reference", "Revision", "Ordinal")
            """);
    }

    private static string AssignmentOccurrenceColumns(string text, string number) => $"""
        "Tenant" {text} NOT NULL, "Reference" {text} NOT NULL,
        "Revision" {number} NOT NULL CHECK ("Revision" > 0),
        "Ordinal" integer NOT NULL CHECK ("Ordinal" > 0),
        "Declaration" {text} NOT NULL, "ActivityExecution" {text} NOT NULL,
        "RecordedAt" {number} NOT NULL, "Disposition" integer NOT NULL CHECK ("Disposition" BETWEEN 0 AND 3),
        PRIMARY KEY ({AssignmentKey}),
        FOREIGN KEY ("Tenant", "Reference") REFERENCES "FoundationWorkflowHistory" ("Tenant", "Reference") ON DELETE CASCADE
        """;

    private static string AssignmentPayloadColumns(string text, string number, string binary) => $"""
        "Tenant" {text} NOT NULL, "Reference" {text} NOT NULL, "Revision" {number} NOT NULL, "Ordinal" integer NOT NULL,
        "ExpiresAt" {number} NOT NULL, "Payload" {binary} NOT NULL,
        PRIMARY KEY ({AssignmentKey}),
        FOREIGN KEY ({AssignmentKey}) REFERENCES "{AssignmentOccurrences}" ({AssignmentKey}) ON DELETE CASCADE
        """;

    private static string AssignmentReadColumns(string text, string number) => $"""
        "Id" {text} PRIMARY KEY NOT NULL, "Tenant" {text} NOT NULL, "Reference" {text} NOT NULL,
        "Revision" {number} NOT NULL, "Ordinal" integer NOT NULL, "ReadAt" {number} NOT NULL,
        "Subject" {text} NOT NULL, "Correlation" {text} NOT NULL,
        FOREIGN KEY ({AssignmentKey}) REFERENCES "{AssignmentOccurrences}" ({AssignmentKey}) ON DELETE CASCADE
        """;

    private static Task InstallPostgresAssignmentsAsync(KernelDb db, CancellationToken token)
    {
        const string text = """text COLLATE "C" """;
        return db.Database.ExecuteSqlRawAsync($"""
            CREATE TABLE "{AssignmentOccurrences}" ({AssignmentOccurrenceColumns(text, "bigint")});
            CREATE TABLE "{AssignmentPayloads}" ({AssignmentPayloadColumns(text, "bigint", "bytea")});
            CREATE TABLE "{AssignmentPayloadReads}" ({AssignmentReadColumns(text, "bigint")});
            CREATE INDEX "{AssignmentAuditOccurrence}" ON "{AssignmentPayloadReads}" ({AssignmentKey});
            CREATE INDEX "{AssignmentExpiry}" ON "{AssignmentPayloads}" ("Tenant", "ExpiresAt", "Reference", "Revision", "Ordinal")
            """, token);
    }

    private static async Task RequirePostgresAssignmentSchemaAsync(KernelDb db, CancellationToken token)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT (
                SELECT count(*) = 3 FROM pg_catalog.pg_class relation
                WHERE relation.oid IN (to_regclass('"FoundationAssignmentOccurrences"'),
                    to_regclass('"FoundationAssignmentPayloads"'), to_regclass('"FoundationAssignmentPayloadReads"'))
                  AND relation.relkind = 'r'
                  AND relation.relnamespace = (SELECT relnamespace FROM pg_catalog.pg_class WHERE oid = to_regclass('"Instances"'))
            ) AND (
                SELECT count(*) = 3 FROM pg_catalog.pg_constraint key
                WHERE key.contype = 'f' AND key.confdeltype = 'c' AND key.convalidated
                  AND ((key.conrelid = to_regclass('"FoundationAssignmentOccurrences"')
                        AND key.confrelid = to_regclass('"FoundationWorkflowHistory"')
                        AND key.conkey = ARRAY[1, 2]::smallint[] AND key.confkey = ARRAY[1, 2]::smallint[])
                    OR (key.conrelid = to_regclass('"FoundationAssignmentPayloads"')
                        AND key.confrelid = to_regclass('"FoundationAssignmentOccurrences"')
                        AND key.conkey = ARRAY[1, 2, 3, 4]::smallint[] AND key.confkey = ARRAY[1, 2, 3, 4]::smallint[])
                    OR (key.conrelid = to_regclass('"FoundationAssignmentPayloadReads"')
                        AND key.confrelid = to_regclass('"FoundationAssignmentOccurrences"')
                        AND key.conkey = ARRAY[2, 3, 4, 5]::smallint[] AND key.confkey = ARRAY[1, 2, 3, 4]::smallint[]))
            ) AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("The assignment capture tables are missing or incomplete in the installed root schema.");
    }

    internal sealed record RootAssignmentCheckpoint(WorkerRoot Root, long Revision, IReadOnlyList<Contract.ActorAssignmentCapture> Assignments)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            if (!db.UsesRootAssignmentCapture) return false;

            var committedAt = await db.Database.SqlQuery<long?>($"""
                SELECT history."UpdatedAt" AS "Value"
                FROM "FoundationWorkflowHistory" history
                JOIN "Instances" i ON i."FoundationTenant" = history."Tenant" AND i."FoundationReference" = history."Reference"
                WHERE history."Tenant" = {Root.Tenant} AND history."Reference" = {Root.Reference}
                    AND history."Revision" = {Revision} AND i."Revision" = {Revision}
                    AND i."Id" = {Root.Actor} AND i."Partition" = {Root.Partition} AND NOT i."Retired"
                """).SingleOrDefaultAsync(token);
            if (committedAt is not { } recordedAt) return false;

            var remainingBytes = Contract.ActorAssignmentCapture.MaximumTurnBytes;
            const int batchSize = 100;
            for (var start = 0; start < Assignments.Count; start += batchSize)
            {
                var count = Math.Min(batchSize, Assignments.Count - start);
                var occurrences = new List<object?[]>(count);
                var payloads = new List<object?[]>(count);
                for (var index = start; index < start + count; index++)
                {
                    var assignment = Assignments[index];
                    var payload = assignment.Payload;
                    if ((payload is not null && (remainingBytes -= payload.Length) < 0) ||
                        assignment.RetentionMilliseconds is <= 0 or > Contract.ActorAssignmentCapture.MaximumRetentionMilliseconds)
                        return false;

                    var ordinal = index + 1;
                    var disposition = payload is null ? Contract.ActorAssignmentDisposition.Omitted : Contract.ActorAssignmentDisposition.Captured;
                    occurrences.Add([Root.Tenant, Root.Reference, Revision, ordinal, assignment.Declaration,
                        assignment.ActivityExecution, recordedAt, (int)disposition]);
                    if (payload is not null)
                        payloads.Add([Root.Tenant, Root.Reference, Revision, ordinal, checked(recordedAt + assignment.RetentionMilliseconds), payload]);
                }

                if (!await WriteAssignmentRowsAsync(db, """
                    INSERT INTO "FoundationAssignmentOccurrences"
                        ("Tenant", "Reference", "Revision", "Ordinal", "Declaration", "ActivityExecution", "RecordedAt", "Disposition")
                    """, occurrences, token) ||
                    !await WriteAssignmentRowsAsync(db, """
                    INSERT INTO "FoundationAssignmentPayloads" ("Tenant", "Reference", "Revision", "Ordinal", "ExpiresAt", "Payload")
                    """, payloads, token))
                    return false;
            }
            return true;
        }
    }

    private static async Task<bool> WriteAssignmentRowsAsync(KernelDb db, string insert, List<object?[]> rows, CancellationToken token)
    {
        if (rows.Count == 0) return true;
        var sql = new StringBuilder(insert).Append(" VALUES ");
        var parameters = new List<object?>(rows.Count * rows[0].Length);
        foreach (var row in rows)
        {
            if (parameters.Count > 0) sql.Append(", ");
            sql.Append('(');
            for (var column = 0; column < row.Length; column++)
            {
                if (column > 0) sql.Append(", ");
                sql.Append('{').Append(parameters.Count).Append('}');
                parameters.Add(row[column]);
            }
            sql.Append(')');
        }
        var statement = FormattableStringFactory.Create(sql.ToString(), parameters.ToArray());
        return await db.Database.ExecuteSqlInterpolatedAsync(statement, token) == rows.Count;
    }

    private sealed record AssignmentRow(long Revision, int Ordinal, string Declaration, string ActivityExecution, long RecordedAt, int Disposition);
    private sealed record AssignmentPosition(string Reference, long Revision, int Ordinal);
    private sealed record AssignmentBytes(long ExpiresAt, byte[] Payload);

    internal async Task<IReadOnlyList<Contract.ActorAssignmentOccurrence>> ListRootAssignmentsAsync(string tenant, string reference,
        long afterRevision, int afterOrdinal, int limit, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootAssignmentCapture) return [];
        await using var transaction = await BeginAssignmentOperationAsync(db, writes: false, token);
        var now = await ReadInlineClockAsync(db, token);
        var expired = (int)Contract.ActorAssignmentDisposition.Expired;
        var rows = await db.Database.SqlQuery<AssignmentRow>($"""
            SELECT o."Revision", o."Ordinal", o."Declaration", o."ActivityExecution", o."RecordedAt",
                CASE WHEN p."ExpiresAt" <= {now} THEN {expired} ELSE o."Disposition" END AS "Disposition"
            FROM "FoundationAssignmentOccurrences" o
            LEFT JOIN "FoundationAssignmentPayloads" p USING ("Tenant", "Reference", "Revision", "Ordinal")
            WHERE o."Tenant" = {tenant} AND o."Reference" = {reference}
                AND (o."Revision" > {afterRevision} OR (o."Revision" = {afterRevision} AND o."Ordinal" > {afterOrdinal}))
            ORDER BY o."Revision", o."Ordinal"
            LIMIT {Math.Clamp(limit, 1, AssignmentPageLimit)}
            """).ToListAsync(token);
        return rows.Select(row => new Contract.ActorAssignmentOccurrence(row.Revision, row.Ordinal, row.Declaration,
            row.ActivityExecution, row.RecordedAt, (Contract.ActorAssignmentDisposition)row.Disposition)).ToArray();
    }

    internal async Task<Contract.ActorAssignmentPayload?> ReadRootAssignmentAsync(string tenant, string reference,
        long revision, int ordinal, string subject, string correlation, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > 1024 ||
            string.IsNullOrWhiteSpace(correlation) || correlation.Length > 1024)
            return null;

        await using var db = create();
        if (!db.UsesRootAssignmentCapture) return null;
        await using var transaction = await BeginAssignmentOperationAsync(db, writes: true, token);
        var found = await LockAssignmentAsync(db, tenant, reference, revision, ordinal, token);
        if (found is not { } disposition) return null;
        if (disposition != Contract.ActorAssignmentDisposition.Captured) return new(disposition, null);

        var now = await ReadInlineClockAsync(db, token);
        var expired = await IsAssignmentDueAsync(db, tenant, reference, revision, ordinal, now, token);
        if (expired)
        {
            await RemoveAssignmentAsync(db, tenant, reference, revision, ordinal, Contract.ActorAssignmentDisposition.Expired, token);
            await transaction!.CommitAsync(token);
            return new(Contract.ActorAssignmentDisposition.Expired, null);
        }

        var bytes = await db.Database.SqlQuery<AssignmentBytes>($"""
            SELECT "ExpiresAt", "Payload" FROM "FoundationAssignmentPayloads"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
            """).SingleAsync(token);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationAssignmentPayloadReads" ("Id", "Tenant", "Reference", "Revision", "Ordinal", "ReadAt", "Subject", "Correlation")
            VALUES ({Guid.NewGuid().ToString("N")}, {tenant}, {reference}, {revision}, {ordinal}, {now}, {subject}, {correlation})
            """, token);
        if (inserted != 1) throw new InvalidOperationException("The assignment read audit could not be recorded.");
        await transaction!.CommitAsync(token);
        return new(Contract.ActorAssignmentDisposition.Captured, bytes.Payload);
    }

    internal async Task<bool> EraseRootAssignmentAsync(string tenant, string reference, long revision, int ordinal, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootAssignmentCapture) return false;
        await using var transaction = await BeginAssignmentOperationAsync(db, writes: true, token);
        var disposition = await LockAssignmentAsync(db, tenant, reference, revision, ordinal, token);
        if (disposition == Contract.ActorAssignmentDisposition.Captured)
        {
            var now = await ReadInlineClockAsync(db, token);
            var expired = await IsAssignmentDueAsync(db, tenant, reference, revision, ordinal, now, token);
            var unavailable = expired ? Contract.ActorAssignmentDisposition.Expired : Contract.ActorAssignmentDisposition.Erased;
            await RemoveAssignmentAsync(db, tenant, reference, revision, ordinal, unavailable, token);
            await transaction!.CommitAsync(token);
        }
        return disposition is not null;
    }

    internal async Task<int> ExpireRootAssignmentsAsync(string tenant, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootAssignmentCapture) return 0;
        await using var transaction = await BeginAssignmentOperationAsync(db, writes: true, token);
        var now = await ReadInlineClockAsync(db, token);
        var due = await db.Database.SqlQuery<AssignmentPosition>($"""
            SELECT "Reference", "Revision", "Ordinal" FROM "FoundationAssignmentPayloads"
            WHERE "Tenant" = {tenant} AND "ExpiresAt" <= {now}
            ORDER BY "ExpiresAt", "Reference", "Revision", "Ordinal" LIMIT {AssignmentPageLimit}
            """).ToListAsync(token);
        var removed = 0;
        foreach (var item in due)
        {
            if (await LockAssignmentAsync(db, tenant, item.Reference, item.Revision, item.Ordinal, token) !=
                Contract.ActorAssignmentDisposition.Captured)
                continue;
            await RemoveAssignmentAsync(db, tenant, item.Reference, item.Revision, item.Ordinal, Contract.ActorAssignmentDisposition.Expired, token);
            removed++;
        }
        await transaction!.CommitAsync(token);
        return removed;
    }

    private static async ValueTask<IDbContextTransaction?> BeginAssignmentOperationAsync(KernelDb db, bool writes, CancellationToken token)
    {
        if (db.Database.IsNpgsql()) return await BeginPinnedRootOperationAsync(db, token);
        if (!writes)
        {
            await RequireSqliteOperationalFormatAsync(db, token);
            return null;
        }

        var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await RequireSqliteOperationalFormatAsync(db, token);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private static async Task<Contract.ActorAssignmentDisposition?> LockAssignmentAsync(KernelDb db, string tenant,
        string reference, long revision, int ordinal, CancellationToken token)
    {
        FormattableString query = $"""
            SELECT "Disposition" AS "Value" FROM "FoundationAssignmentOccurrences"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
            """;
        if (db.Database.IsNpgsql())
            query = FormattableStringFactory.Create(query.Format + " FOR UPDATE", query.GetArguments());
        var rows = await db.Database.SqlQuery<int>(query).ToListAsync(token);
        return rows is [var value] ? (Contract.ActorAssignmentDisposition)value : null;
    }

    private static Task<bool> IsAssignmentDueAsync(KernelDb db, string tenant, string reference, long revision, int ordinal,
        long now, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT ("ExpiresAt" <= {now}) AS "Value" FROM "FoundationAssignmentPayloads"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
            """).SingleAsync(token);

    private static async Task RemoveAssignmentAsync(KernelDb db, string tenant, string reference, long revision, int ordinal,
        Contract.ActorAssignmentDisposition disposition, CancellationToken token)
    {
        var deleted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "FoundationAssignmentPayloads"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
            """, token);
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "FoundationAssignmentOccurrences" SET "Disposition" = {(int)disposition}
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
            """, token);
        if (deleted != 1 || updated != 1) throw new InvalidOperationException("The assignment payload could not be removed.");
    }
}
