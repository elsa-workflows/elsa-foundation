using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

// The writer's Playback rows (#6350, owner decision of 2 December). The writer appends a journal row with its sequence
// numbers (SequencedJournal.InsertStatement), then the Playback rows below in the same transaction: the host
// classifies the row's entries, and plain statements number the playable observations against the actor's earlier rows.
// The database parses no JSON.
internal static class PlaybackWriter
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
    internal static string PlaybackRows(IJournalSql dialect, string candidates) =>
        PlaybackRows(candidates, "\"elsa_engine_journal\"", LastOrdinal(dialect, " AND prior.\"Sequence\" < j.\"FirstSequence\""));

    // One position per batch. Materialize the previous ordinal once, including rows inserted by
    // earlier batches under the same partition fence. A lookup per activity can outlive the lease.
    internal static string PlaybackBatch(IJournalSql dialect, string candidates, string position)
    {
        var journal = dialect.Last($"""
            j."Partition", j."Position", j."Actor", j."Revision", j."FirstSequence", j."RecordedAt",
                {LastOrdinal(dialect, "")} AS "LastOrdinal"
            FROM {position} JOIN "elsa_engine_journal" j ON j."Partition" = f."vPartition" AND j."Position" = f."vPosition"
            """, "j.\"Position\"");
        return PlaybackRows(candidates, journal, "j.\"LastOrdinal\"");
    }

    private static string LastOrdinal(IJournalSql dialect, string filter) => dialect.Last($"""
        prior."Ordinal" FROM "{PlaybackName}" prior
        WHERE prior."Partition" = j."Partition" AND prior."Actor" = j."Actor"{filter}
        """, "prior.\"Sequence\"");

    private static string PlaybackRows(string candidates, string journal, string lastOrdinal) => $"""
        INSERT INTO "{PlaybackName}" ("Partition", "Actor", "Activity", "Ordinal",
            "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt", "Parent")
        SELECT j."Partition", j."Actor", f."vActivity",
            COALESCE({lastOrdinal}, -1)
                + ROW_NUMBER() OVER (PARTITION BY j."Partition", j."Actor" ORDER BY f."vSlot"),
            j."FirstSequence" + f."vSlot", j."Revision", f."vSlot", f."vObservation", j."RecordedAt", f."vParent"
        FROM {candidates} JOIN {journal} j ON j."Partition" = f."vPartition" AND j."Position" = f."vPosition"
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
    internal static string PlaybackScopeRowsFromWriter(IJournalSql dialect, string candidates) => dialect.InsertRecursive($"""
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
}
