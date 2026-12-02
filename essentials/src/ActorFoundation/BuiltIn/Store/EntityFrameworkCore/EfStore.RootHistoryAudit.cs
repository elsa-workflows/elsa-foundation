using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kernel.EntityFramework;

/// <summary>A sequenced journal row whose stored history differs from the audit's re-derivation. <see cref="Part"/> is "range", "playback", "invalid" or "scopes".</summary>
internal sealed record RootHistoryMismatch(int Partition, long Position, string Actor, string Part);

// The on-demand history audit (#6350, owner decision of 2 December). The writer writes each qualified journal row's range,
// Playback rows, invalid mark and scope memberships in its commit; the audit re-derives them for a window of journal
// positions with the SQL the projection triggers ran (PlaybackObservations, PlaybackFirstRows, PlaybackInvalidRows,
// PlaybackScopeRows), which reads the raw entries and the stored observations independently of the host classifier, and
// reports every row whose stored history differs. It reads one consistent snapshot and writes nothing.
public sealed partial class EfStore
{
    private sealed record AuditedRow(int Partition, long Position, string Actor, long Revision, long? FirstSequence, long? RecordedAt);

    /// <summary>Re-derives the history of every qualified or sequenced journal row whose position lies in [<paramref name="fromPosition"/>, <paramref name="toPosition"/>], in every partition, and returns the rows that differ.</summary>
    internal static async Task<IReadOnlyList<RootHistoryMismatch>> AuditRootHistoryAsync(KernelDb db, long fromPosition, long toPosition,
        CancellationToken token)
    {
        if (!db.UsesRootSequencedJournal) throw new InvalidOperationException("The store's profile has no sequenced journal to audit.");
        var sqlite = !db.Database.IsNpgsql();
        // One snapshot: the caller's transaction, or a read-only one of the audit's own (on SQLite a deferred one, which takes
        // no write lock and works on a read-only file).
        // The audit's commands carry the transaction themselves; EF's own transaction state is left alone.
        DbTransaction? own = null;
        var opened = false;
        try
        {
            if (db.Database.CurrentTransaction is { } caller)
            {
                // Expected and actual rows must come from one snapshot: PostgreSQL's Read Committed takes one per statement.
                if (!sqlite && caller.GetDbTransaction().IsolationLevel is not (IsolationLevel.RepeatableRead or IsolationLevel.Serializable or IsolationLevel.Snapshot))
                    throw new InvalidOperationException("The history audit needs a Repeatable Read or Serializable transaction.");
            }
            else
            {
                await db.Database.OpenConnectionAsync(token);
                opened = true;
                own = sqlite
                    ? ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true)
                    : await db.Database.GetDbConnection().BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
                if (!sqlite)
                {
                    await using var readOnly = Command(db.Database.GetDbConnection(), own, "SET TRANSACTION READ ONLY");
                    await readOnly.ExecuteNonQueryAsync(token);
                }
            }
            return await AuditAsync();
        }
        finally
        {
            if (own is not null) await own.DisposeAsync();
            if (opened) await db.Database.CloseConnectionAsync();
        }

        async Task<IReadOnlyList<RootHistoryMismatch>> AuditAsync()
        {
            var connection = db.Database.GetDbConnection();
            // Every journal row that qualifies (a positive revision of a born root) or has a range: a qualified row without
            // history is reported as a range difference.
            var rows = new List<AuditedRow>();
            await using (var list = Command(connection, Transaction(), $"""
                SELECT j."Partition", j."Position", j."Instance", j."Revision", s."FirstSequence", s."RecordedAt"
                FROM "Journal" j LEFT JOIN "{SequencedJournalName}" s ON s."Partition" = j."Partition" AND s."Position" = j."Position"
                WHERE j."Position" BETWEEN @from AND @to AND (s."Position" IS NOT NULL OR j."Revision" > 0 AND EXISTS (
                    SELECT 1 FROM "FoundationRootBirths" b WHERE b."Partition" = j."Partition" AND b."Actor" = j."Instance" AND b."Creation" = 1))
                ORDER BY j."Partition", j."Position"
                """, ("from", fromPosition), ("to", toPosition)))
            await using (var reader = await list.ExecuteReaderAsync(token))
                while (await reader.ReadAsync(token))
                    rows.Add(new(reader.GetInt32(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt64(3),
                        reader.IsDBNull(4) ? null : reader.GetInt64(4), reader.IsDBNull(5) ? null : reader.GetInt64(5)));

            var observations = sqlite ? SqlitePlaybackObservations : PostgresPlaybackObservations;
            var checks = new List<(string Part, string Expected, string Actual)>
            {
                ("range", "SELECT 1 AS \"Valid\"", RangeRederived(sqlite))
            };
            if (db.UsesRootPlayback)
            {
                checks.Add(("playback", PlaybackFirstRows(observations, bounded: true), $"""
                    SELECT "Partition", "Actor", "Position", "Activity", "Ordinal", "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt"
                    FROM "{PlaybackName}" WHERE "Partition" = NEW."Partition" AND "Position" = NEW."Position"
                    """));
                checks.Add(("invalid", PlaybackInvalidRows(observations), $"""
                    SELECT "Partition", "Actor", "Position", "Sequence" FROM "{PlaybackInvalidName}"
                    WHERE "Partition" = NEW."Partition" AND "Position" = NEW."Position"
                    """));
            }
            if (db.UsesRootPlaybackDescendants)
                checks.Add(("scopes", sqlite ? SqlitePlaybackScopeRows : PostgresPlaybackScopeRows, $"""
                    SELECT p."Partition", p."Actor", member."Scope", p."Activity", member."Ordinal", member."Sequence", member."Known"
                    FROM "{PlaybackName}" p JOIN "{PlaybackScopesName}" member ON member."Partition" = p."Partition"
                        AND member."Actor" = p."Actor" AND member."Activity" = p."Activity"
                    WHERE p."Partition" = NEW."Partition" AND p."Position" = NEW."Position"
                    """));

            var mismatches = new List<RootHistoryMismatch>();
            foreach (var row in rows)
            {
                if (row.FirstSequence is null)
                {
                    mismatches.Add(new(row.Partition, row.Position, row.Actor, "range"));
                    continue;
                }
                foreach (var (part, expected, actual) in checks)
                    if (!(await ReadAsync(expected, row)).SequenceEqual(await ReadAsync(actual, row), StringComparer.Ordinal))
                        mismatches.Add(new(row.Partition, row.Position, row.Actor, part));
            }
            return mismatches;
        }

        // The rows a statement returns for one journal row, each as its values' invariant text, sorted: the comparison is a
        // multiset comparison. NEW is the audited row, bound as parameters.
        async Task<List<string>> ReadAsync(string sql, AuditedRow row)
        {
            await using var command = Command(db.Database.GetDbConnection(), Transaction(), Bind(sql),
                ("p", row.Partition), ("a", row.Actor), ("q", row.Position), ("r", row.Revision), ("f", row.FirstSequence!.Value), ("t", row.RecordedAt!.Value));
            await using var reader = await command.ExecuteReaderAsync(token);
            var values = new List<string>();
            while (await reader.ReadAsync(token))
                values.Add(string.Join('\u001f', Enumerable.Range(0, reader.FieldCount).Select(field =>
                    reader.IsDBNull(field) ? "␀" : Convert.ToString(reader.GetValue(field), CultureInfo.InvariantCulture))));
            values.Sort(StringComparer.Ordinal);
            return values;
        }

        DbTransaction Transaction() => own ?? db.Database.CurrentTransaction!.GetDbTransaction();

        static string Bind(string sql) => sql.Replace("NEW.\"Partition\"", "@p", StringComparison.Ordinal)
            .Replace("NEW.\"Actor\"", "@a", StringComparison.Ordinal).Replace("NEW.\"Position\"", "@q", StringComparison.Ordinal)
            .Replace("NEW.\"Revision\"", "@r", StringComparison.Ordinal).Replace("NEW.\"FirstSequence\"", "@f", StringComparison.Ordinal)
            .Replace("NEW.\"RecordedAt\"", "@t", StringComparison.Ordinal);
    }

    // One row with 1 when the range matches its raw journal row: the same actor and a qualifying revision, as many sequences as
    // the row holds entries (a JSON array's length, at least one; one for any other value), its byte count, a birth, and no
    // gap after the actor's previous retained range (by journal position). A missing raw row or any difference returns 0.
    private static string RangeRederived(bool sqlite) => $"""
        SELECT CASE WHEN j."Instance" = s."Actor" AND j."Revision" = s."Revision" AND j."Revision" > 0
            AND s."LastSequence" - s."FirstSequence" + 1 = {(sqlite
                ? """max(CASE WHEN json_type(j."Entries") = 'array' THEN json_array_length(j."Entries") ELSE 1 END, 1)"""
                : """GREATEST(CASE WHEN json_typeof(j."Entries"::json) = 'array' THEN json_array_length(j."Entries"::json) ELSE 1 END, 1)""")}
            AND s."EntryBytes" = octet_length(j."Entries")
            AND EXISTS (SELECT 1 FROM "FoundationRootBirths" b WHERE b."Partition" = s."Partition" AND b."Actor" = s."Actor" AND b."Creation" = 1)
            AND s."FirstSequence" = COALESCE((SELECT e."LastSequence" + 1 FROM "{SequencedJournalName}" e
                WHERE e."Partition" = s."Partition" AND e."Actor" = s."Actor" AND e."Position" < s."Position"
                ORDER BY e."Position" DESC LIMIT 1), s."FirstSequence")
            THEN 1 ELSE 0 END AS "Valid"
        FROM "{SequencedJournalName}" s LEFT JOIN "Journal" j ON j."Partition" = s."Partition" AND j."Position" = s."Position"
        WHERE s."Partition" = NEW."Partition" AND s."Position" = NEW."Position"
        """;

    private static DbCommand Command(DbConnection connection, DbTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        return command;
    }
}
