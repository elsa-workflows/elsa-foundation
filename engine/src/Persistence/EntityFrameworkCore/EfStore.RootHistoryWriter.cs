using System.Text.Json;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

// The writer's Playback rows (#6350, owner decision of 2 December). The writer appends a journal row with its sequence
// numbers (JournalRows), then the Playback rows below in the same transaction: the host
// classifies the row's entries, and plain statements number the playable observations against the actor's earlier rows.
// The database parses no JSON.
public sealed partial class EfStore
{
    private const string PlaybackName = "elsa_engine_playback_activity";
    private const string PlaybackInvalidName = "elsa_engine_playback_gap";
    private const string PlaybackScopesName = "elsa_engine_playback_scope";

    /// <summary>The scope that lists the activities whose path to the root is unknown. No activity has this name.</summary>
    internal const string UnknownScope = "";

    /// <summary>
    /// The candidates' Playback rows: each joins its journal row for the actor, sequence, revision and time, takes the next
    /// ordinals after the actor's earlier rows in slot order, and is skipped when the activity already has a row.
    /// <paramref name="candidates"/> is a derived table <c>f</c> with "vPartition", "vPosition", "vSlot", "vActivity",
    /// "vObservation" and "vParent".
    /// </summary>
    internal static string PlaybackRows(CommitDialect dialect, string candidates) => $"""
        INSERT INTO "{PlaybackName}" ("Partition", "Actor", "Activity", "Ordinal",
            "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt", "Parent")
        SELECT j."Partition", j."Actor", f."vActivity",
            COALESCE({dialect.Last($"""
                prior."Ordinal" FROM "{PlaybackName}" prior
                WHERE prior."Partition" = j."Partition" AND prior."Actor" = j."Actor" AND prior."Sequence" < j."FirstSequence"
                """, "prior.\"Sequence\"")}, -1)
                + ROW_NUMBER() OVER (PARTITION BY j."Partition", j."Actor" ORDER BY f."vSlot"),
            j."FirstSequence" + f."vSlot", j."Revision", f."vSlot", f."vObservation", j."RecordedAt", f."vParent"
        FROM {candidates} JOIN "elsa_engine_journal" j ON j."Partition" = f."vPartition" AND j."Position" = f."vPosition"
        WHERE NOT EXISTS (SELECT 1 FROM "{PlaybackName}" existing WHERE existing."Partition" = j."Partition"
            AND existing."Actor" = j."Actor" AND existing."Activity" = f."vActivity" AND existing."Sequence" < j."FirstSequence")
        """;

    /// <summary>The marks of rows with an invalid entry: <paramref name="invalid"/> is a derived table <c>i</c> with "vPartition", "vPosition" and "vSlot".</summary>
    internal static string PlaybackInvalidMarks(string invalid) => $"""
        INSERT INTO "{PlaybackInvalidName}" ("Partition", "Actor", "Sequence")
        SELECT j."Partition", j."Actor", j."FirstSequence" + i."vSlot"
        FROM {invalid} JOIN "elsa_engine_journal" j ON j."Partition" = i."vPartition" AND j."Position" = i."vPosition"
        """;

    /// <summary>
    /// The scope memberships of the Playback rows just written at the positions of <paramref name="candidates"/> (as in
    /// <see cref="PlaybackRows"/>): one for every composite activity on each row's path through its parents, using only
    /// earlier rows of the actor (a later parent arrival cannot complete an older window), at most 255 deep. A path that does
    /// not reach a root gives one row in <see cref="UnknownScope"/>. Ordinals start at 1: the composite activity itself,
    /// which has no row, is the first of its scope.
    /// </summary>
    internal static string PlaybackScopeRowsFromWriter(CommitDialect dialect, string candidates) => dialect.InsertRecursive($"""
        INSERT INTO "{PlaybackScopesName}" ("Partition", "Actor", "Scope", "Sequence", "Ordinal")
        """, $"""
        ancestry ("Partition", "Actor", "FirstSequence", "Sequence", "Scope", "AncestorSequence", "Parent", "Depth") AS (
            SELECT p."Partition", p."Actor", j."FirstSequence", p."Sequence", p."Activity", p."Sequence", p."Parent", 0
            FROM (SELECT DISTINCT f."vPartition", f."vPosition" FROM {candidates}) q
            JOIN "elsa_engine_journal" j ON j."Partition" = q."vPartition" AND j."Position" = q."vPosition"
            JOIN "{PlaybackName}" p ON p."Partition" = j."Partition" AND p."Actor" = j."Actor"
                AND p."Sequence" BETWEEN j."FirstSequence" AND j."LastSequence"
            UNION ALL
            SELECT a."Partition", a."Actor", a."FirstSequence", a."Sequence", parent."Activity", parent."Sequence", parent."Parent", a."Depth" + 1
            FROM ancestry a JOIN "{PlaybackName}" parent ON parent."Partition" = a."Partition"
                AND parent."Actor" = a."Actor" AND parent."Activity" = a."Parent" AND parent."Sequence" < a."AncestorSequence"
            WHERE a."Depth" < 255
        ), verified AS (
            SELECT "Partition", "Actor", "Sequence", MAX(CASE WHEN "Parent" IS NULL THEN 1 ELSE 0 END) AS "Known"
            FROM ancestry GROUP BY "Partition", "Actor", "Sequence"
        ), member AS (
            SELECT a."Partition", a."Actor", a."FirstSequence", a."Sequence", CASE WHEN v."Known" = 1 THEN a."Scope" ELSE '{UnknownScope}' END AS "Scope"
            FROM ancestry a JOIN verified v ON v."Partition" = a."Partition" AND v."Actor" = a."Actor" AND v."Sequence" = a."Sequence"
            WHERE v."Known" = 1 AND a."Depth" > 0 OR v."Known" = 0 AND a."Depth" = 0
        )
        """, $"""
        SELECT m."Partition", m."Actor", m."Scope", m."Sequence",
            COALESCE({dialect.Last($"""
                prior."Ordinal" FROM "{PlaybackScopesName}" prior
                WHERE prior."Partition" = m."Partition" AND prior."Actor" = m."Actor" AND prior."Scope" = m."Scope" AND prior."Sequence" < m."FirstSequence"
                """, "prior.\"Sequence\"")}, 0) +
                ROW_NUMBER() OVER (PARTITION BY m."Partition", m."Actor", m."Scope" ORDER BY m."Sequence")
        FROM member m
        """);

    /// <summary>
    /// Appends the journal rows of <paramref name="rows"/>, a derived table <c>r</c> with "vPartition", "vPosition",
    /// "vActor", "vRevision", "vEntries", "vCount" (<see cref="SequencedJournalEntryCount"/>) and "vBytes". A row's entries
    /// take the actor's next sequence numbers. A statement holds at most one row of an actor: a batch changes an actor once
    /// (StoreBatchRules).
    /// </summary>
    internal static string JournalRows(CommitDialect dialect, string rows) => $"""
        INSERT INTO "elsa_engine_journal" ("Partition", "Position", "Actor", "Revision", "Entries",
            "FirstSequence", "LastSequence", "EntryBytes", "RecordedAt")
        SELECT a."vPartition", a."vPosition", a."vActor", a."vRevision", a."vEntries", a."Last" + 1, a."Last" + a."vCount", a."vBytes", {dialect.Now}
        FROM (
            SELECT r.*, coalesce({dialect.Last("""
                prior."LastSequence" FROM "elsa_engine_journal" prior
                WHERE prior."Partition" = r."vPartition" AND prior."Actor" = r."vActor" AND prior."LastSequence" IS NOT NULL
                """, "prior.\"LastSequence\"")}, 0) AS "Last"
            FROM {rows}
        ) a
        ORDER BY a."vPartition", a."vPosition"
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

    /// <summary>The size of a journal row's entries in UTF-8, as the databases store them.</summary>
    internal static long JournalBytes(string entries) => System.Text.Encoding.UTF8.GetByteCount(entries);
}
