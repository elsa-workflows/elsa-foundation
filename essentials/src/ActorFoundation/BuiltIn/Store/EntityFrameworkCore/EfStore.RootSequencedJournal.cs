using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private const int SequencedJournalEntryBytes = 256 * 1024;
    private const int SequencedJournalPageBytes = 1024 * 1024;
    private const long MaximumJournalSequence = 9_007_199_254_740_991;
    private const int MaximumSequencedJournalPageSize = 500;
    internal const string PostgresJournalClock = "floor(extract(epoch from clock_timestamp()) * 1000)::bigint";

    private const string SequencedJournalName = "FoundationSequencedJournal";

    /// <summary>
    /// The ranges of the journal rows a writer has just appended: <paramref name="rows"/> is a derived table <c>r</c> with
    /// columns <c>"vPartition"</c>, <c>"vPosition"</c> and <c>"vCount"</c>, the entry count the host counted
    /// (<see cref="SequencedJournalEntryCount"/>). Rows that do not qualify are skipped. <paramref name="clock"/> is the engine's
    /// millisecond clock (<see cref="WorkflowHistoryStatements.JournalRanges"/> supplies it).
    /// </summary>
    internal static string SequencedJournalRanges(string rows, string clock) => $"""
        INSERT INTO "{SequencedJournalName}" (
            "Partition", "Position", "Actor", "Revision", "FirstSequence", "LastSequence", "EntryBytes", "RecordedAt")
        SELECT a."Partition", a."Position", a."Instance", a."Revision", a."Last" + 1, a."Last" + a."Count", a."Bytes",
            {clock}
        FROM (
            SELECT j."Partition", j."Position", j."Instance", j."Revision", r."vCount" AS "Count", octet_length(j."Entries") AS "Bytes",
                coalesce((SELECT s."LastSequence" FROM "{SequencedJournalName}" s
                    WHERE s."Partition" = j."Partition" AND s."Actor" = j."Instance"
                    ORDER BY s."LastSequence" DESC LIMIT 1), 0) AS "Last"
            FROM {rows} JOIN "Journal" j ON j."Partition" = r."vPartition" AND j."Position" = r."vPosition"
            WHERE j."Revision" > 0 AND EXISTS (SELECT 1 FROM "FoundationRootBirths" b
                WHERE b."Actor" = j."Instance" AND b."Partition" = j."Partition" AND b."Creation" = 1)
        ) a
        """;

    /// <summary>The entries a journal row holds in the sequenced journal: a JSON array's length, at least one; one for any other value.</summary>
    /// <remarks>Nesting is not limited (the databases' own json accepted any depth); invalid JSON is refused as a store format error.</remarks>
    internal static long SequencedJournalEntryCount(string entries)
    {
        try { return Count(); }
        catch (JsonException error) { throw new StoreFormatException("A journal row holds invalid JSON.", error); }

        long Count()
        {
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(entries), new JsonReaderOptions { MaxDepth = int.MaxValue });
        if (!reader.Read()) throw new StoreFormatException("A journal row holds no JSON value.");
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            reader.Skip();
            if (reader.Read()) throw new StoreFormatException("A journal row holds more than one JSON value.");
            return 1;
        }
        var count = 0L;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            count++;
            reader.Skip();
        }
        if (reader.TokenType != JsonTokenType.EndArray || reader.Read()) throw new StoreFormatException("A journal row holds invalid JSON.");
        return Math.Max(count, 1);
        }
    }

    internal sealed record SequencedJournalRow(long AsOf, long? RootRevision, int? History, long? FirstRevision, long? ExpectedFirstRevision,
        long? RetainedFromSequence, long? LatestSequence, long? LastRecordedAt, long? FirstSequence, long? LastSequence,
        long? Revision, long? RecordedAt, long? BodyBytes, string? Entries,
        int? StoreSchema, int? MessageProtocol, int? JournalCodec);

    internal async Task<ActorSequencedJournalPage?> ReadRootSequencedJournalAsync(string tenant, string reference, long after,
        long? upper, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(after, MaximumJournalSequence);
        if (upper is { } bound)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(bound, after, nameof(upper));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(bound, MaximumJournalSequence, nameof(upper));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaximumSequencedJournalPageSize);
        await using var db = create();
        if (Engine is not null)
            throw new NotSupportedException("This store does not carry the sequenced journal projection.");
        var sqlite = db.Database.IsSqlite();
        if (!sqlite && !postgres) throw new NotSupportedException("The sequenced journal requires a physical foundation store.");

        var expected = db.RequiredFormat;
        // Seek by the last sequence of each row. At most one row can straddle the requested start.
        // Charge the whole raw row from scalar metadata before joining Journal. A commit too large to read,
        // or a single entry too large to return, occupies its sequence interval without loading its body.
        FormattableString query = $"""
            /* root-sequenced-journal */
            WITH marker AS (
                SELECT "StoreSchema", "MessageProtocol", "JournalCodec"
                FROM "KernelStoreVersions" WHERE "Id" = {StoreVersionEntity.MarkerId}
            ), root AS (
                SELECT b."Actor", b."Partition", i."Revision", i."History", /*first-revision*/ AS "ExpectedFirstRevision"
                FROM "FoundationRootBirths" b JOIN "Instances" i
                    ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                    AND i."FoundationReference" = b."Reference" AND i."FoundationTenant" = b."Tenant"
                WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1 AND NOT i."Retired"
                    AND EXISTS (SELECT 1 FROM marker WHERE "StoreSchema" = {expected.StoreSchema}
                        AND "MessageProtocol" = {expected.MessageProtocol} AND "JournalCodec" = {expected.JournalCodec})
            ), head AS MATERIALIZED (
                SELECT root.*,
                    (SELECT s."FirstSequence" FROM "FoundationSequencedJournal" s
                        WHERE s."Partition" = root."Partition" AND s."Actor" = root."Actor"
                        ORDER BY s."LastSequence" LIMIT 1) AS "RetainedFromSequence",
                    (SELECT s."Revision" FROM "FoundationSequencedJournal" s
                        WHERE s."Partition" = root."Partition" AND s."Actor" = root."Actor"
                        ORDER BY s."LastSequence" LIMIT 1) AS "FirstRevision",
                    coalesce((SELECT s."LastSequence" FROM "FoundationSequencedJournal" s
                        WHERE s."Partition" = root."Partition" AND s."Actor" = root."Actor"
                        ORDER BY s."LastSequence" DESC LIMIT 1), 0) AS "LatestSequence"
                FROM root
            ), end_bound AS MATERIALIZED (
                SELECT h.*,
                    (SELECT s."LastSequence" FROM "FoundationSequencedJournal" s
                        WHERE s."Partition" = h."Partition" AND s."Actor" = h."Actor"
                            AND s."LastSequence" >= CASE
                                WHEN coalesce({upper}, h."LatestSequence") < {Math.Min(MaximumJournalSequence, after + limit)}
                                THEN coalesce({upper}, h."LatestSequence") ELSE {Math.Min(MaximumJournalSequence, after + limit)} END
                        ORDER BY s."LastSequence" LIMIT 1) AS "LastPageRow"
                FROM head h WHERE coalesce({upper}, h."LatestSequence") > {after}
            ), slice AS MATERIALIZED (
                SELECT s.* FROM "FoundationSequencedJournal" s
                WHERE s."Partition" = (SELECT "Partition" FROM end_bound)
                    AND s."Actor" = (SELECT "Actor" FROM end_bound)
                    AND s."LastSequence" > {after} AND s."LastSequence" <= (SELECT "LastPageRow" FROM end_bound)
                ORDER BY s."LastSequence" LIMIT {limit}
            ), bodies AS (
                SELECT slice.*,
                    CASE WHEN "EntryBytes" <= {SequencedJournalEntryBytes}
                        OR ("FirstSequence" < "LastSequence" AND "EntryBytes" <= {SequencedJournalPageBytes})
                        THEN "EntryBytes" ELSE 0 END AS "BodyBytes"
                FROM slice
            ), quoted AS (
                SELECT bodies.*, sum("BodyBytes") OVER (ORDER BY "LastSequence" ROWS UNBOUNDED PRECEDING) AS "PageBytes"
                FROM bodies
            ), page AS (
                SELECT q.*, CASE WHEN q."BodyBytes" > 0 THEN
                    (SELECT j."Entries" FROM "Journal" j WHERE j."Partition" = q."Partition" AND j."Position" = q."Position"
                        AND j."Instance" = q."Actor" AND j."Revision" = q."Revision"
                        AND (q."BodyBytes" <= {SequencedJournalEntryBytes} OR octet_length(j."Entries") = q."BodyBytes")) END AS "Entries"
                FROM quoted q
                WHERE q."PageBytes" <= {SequencedJournalPageBytes}
            )
            SELECT /* journal-clock */ AS "AsOf",
                h."Revision" AS "RootRevision", h."History", h."FirstRevision", h."ExpectedFirstRevision",
                h."RetainedFromSequence", h."LatestSequence",
                (SELECT s."RecordedAt" FROM "FoundationSequencedJournal" s
                    WHERE s."Partition" = h."Partition" AND s."Actor" = h."Actor"
                        AND s."LastSequence" >= coalesce({upper}, h."LatestSequence")
                        AND coalesce({upper}, h."LatestSequence") > 0
                    ORDER BY s."LastSequence" LIMIT 1) AS "LastRecordedAt",
                p."FirstSequence", p."LastSequence", p."Revision", p."RecordedAt", p."BodyBytes", p."Entries",
                marker."StoreSchema", marker."MessageProtocol", marker."JournalCodec"
            FROM (SELECT 1) sentinel LEFT JOIN head h ON true LEFT JOIN marker ON true LEFT JOIN page p ON true
            ORDER BY p."LastSequence"
            """;
        var sql = query.Format
            .Replace("/*first-revision*/", """b."FirstRevision" """, StringComparison.Ordinal);
        var statements = RootJournalStatements.For(db);
        try
        {
            return await statements.ReadSequencedPageAsync(db, sql, query.GetArguments(), after, upper, limit, token);
        }
        catch (Exception error) when (statements.IsUnreadableSchema(error))
        {
            throw new StoreFormatException("The sequenced journal has an unreadable schema.", error);
        }
    }

    internal static ActorSequencedJournalPage? BuildSequencedJournalPage(List<SequencedJournalRow> rows,
        long after, long? requestedUpper, int limit, long asOf)
    {
        var head = rows[0];
        if (head.RootRevision is not { } rootRevision) return null;
        var upper = requestedUpper ?? head.LatestSequence!.Value;
        if (upper > head.LatestSequence || after > upper)
            throw new ArgumentException("The requested journal range is no longer retained.", nameof(requestedUpper));
        var through = after;
        var items = new List<SequencedJournalEntry>(limit);
        foreach (var row in rows)
        {
            if (row.FirstSequence is not { } first || row.LastSequence is not { } last) break;
            if (first > through + 1 || items.Count > 0 && first != through + 1 || row.Revision > rootRevision ||
                row.Entries is null && row.BodyBytes > 0)
                throw new StoreFormatException("The sequenced journal range does not match its committed rows.");
            using var document = row.Entries is null ? null : JsonDocument.Parse(row.Entries);
            var entries = document?.RootElement;
            var split = entries is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() > 0;
            var count = last - first + 1;
            if (entries is not null && count != (split ? entries.Value.GetArrayLength() : 1))
                throw new StoreFormatException("The sequenced journal range does not match its committed entry count.");
            var checkEntrySize = row.BodyBytes > SequencedJournalEntryBytes;
            var stop = Math.Min(last, Math.Min(upper, after + limit));
            for (var sequence = through + 1; sequence <= stop; sequence++)
            {
                var ordinal = checked((int)(sequence - first));
                items.Add(new(sequence, row.Revision!.Value, ordinal,
                    split ? ReadEntry(entries!.Value[ordinal], checkEntrySize) : row.Entries, row.RecordedAt!.Value));
                through = sequence;
            }
        }
        if (through == after && through < upper)
            throw new StoreFormatException("The sequenced journal has no retained rows in its acknowledged range.");
        return new(items, head.RetainedFromSequence ?? 0, upper, through, head.LastRecordedAt,
            head.FirstRevision is not null && head.FirstRevision == head.ExpectedFirstRevision &&
            head.History == (int)Durable.History.Full, asOf);
    }

    private static string? ReadEntry(JsonElement entry, bool checkSize) =>
        !checkSize || JsonMarshal.GetRawUtf8Value(entry).Length <= SequencedJournalEntryBytes ? entry.GetRawText() : null;
}
