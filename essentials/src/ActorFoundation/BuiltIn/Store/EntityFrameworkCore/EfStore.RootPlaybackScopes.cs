using System.Runtime.CompilerServices;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal const string PlaybackScopesName = "FoundationJournalPlaybackScopes";

    // Each first observation's immutable path, using only earlier observations of the same actor (the audit's oracle, as
    // above). An unresolved or overlong path records an unknown self row. A later parent arrival cannot make an older
    // frozen window appear complete.
    private static string PlaybackScopeRows(string initialParent, string ancestorParent) => $"""
        WITH RECURSIVE ancestry ("Activity", "Sequence", "Scope", "AncestorSequence", "Parent", "Depth") AS (
            SELECT p."Activity", p."Sequence", p."Activity", p."Sequence", {initialParent}, 0
            FROM "{PlaybackName}" p
            WHERE p."Partition" = NEW."Partition" AND p."Actor" = NEW."Actor" AND p."Position" = NEW."Position"
            UNION ALL
            SELECT a."Activity", a."Sequence", parent."Activity", parent."Sequence", {ancestorParent}, a."Depth" + 1
            FROM ancestry a JOIN "{PlaybackName}" parent ON parent."Partition" = NEW."Partition"
                AND parent."Actor" = NEW."Actor" AND parent."Activity" = a."Parent"
                AND parent."Sequence" < a."AncestorSequence"
            WHERE a."Depth" < 255
        ), verified AS (
            SELECT "Activity", MAX(CASE WHEN "Parent" IS NULL THEN 1 ELSE 0 END) AS "Known"
            FROM ancestry GROUP BY "Activity"
        )
        SELECT NEW."Partition", NEW."Actor", a."Scope", a."Activity",
            COALESCE((SELECT "Ordinal" FROM "{PlaybackScopesName}" prior
                WHERE prior."Partition" = NEW."Partition" AND prior."Actor" = NEW."Actor" AND prior."Scope" = a."Scope"
                    AND prior."Sequence" < NEW."FirstSequence"
                ORDER BY prior."Sequence" DESC LIMIT 1), -1) +
                    ROW_NUMBER() OVER (PARTITION BY a."Scope" ORDER BY a."Sequence") AS "Ordinal",
            a."Sequence", v."Known"
        FROM ancestry a JOIN verified v ON v."Activity" = a."Activity"
        WHERE v."Known" = 1 OR a."Depth" = 0
        """;

    internal static readonly string PostgresPlaybackScopeRows = PlaybackScopeRows(
        """(p."Observation"::json->>'Parent') COLLATE "C" """,
        """(parent."Observation"::json->>'Parent') COLLATE "C" """);

    internal static readonly string SqlitePlaybackScopeRows = PlaybackScopeRows(
        """json_extract(p."Observation", '$.Parent') COLLATE BINARY""",
        """json_extract(parent."Observation", '$.Parent') COLLATE BINARY""");

    internal const string ExactPlaybackObservation = """
        p."Partition" = member."Partition" AND p."Actor" = member."Actor"
            AND p."Activity" = member."Activity" AND p."Sequence" = member."Sequence"
        """;

    private static string ScopedPlaybackRowsSql(RootPlaybackStatements statements) => $$"""
        /* playback scoped rank */
        SELECT p."Activity", member."Ordinal", member."Sequence", p."Revision", p."CommitOrdinal", p."Observation", p."RecordedAt"
        FROM "{{PlaybackScopesName}}" member {{statements.ScopedObservation}}
        WHERE member."Partition" = {0} AND member."Actor" = {1} AND member."Scope" = {2}
        """;

    private static FormattableString PlaybackOrdinalBound(PlaybackRoot root, string? scope, long upper, bool last)
    {
        var direction = last ? "DESC" : "ASC";
        return scope is null
            ? FormattableStringFactory.Create($$"""
                SELECT "Ordinal" FROM "FoundationJournalPlayback"
                WHERE "Partition" = {0} AND "Actor" = {1} AND "Sequence" > {2} AND "Sequence" <= {3}
                ORDER BY "Sequence" {{direction}} LIMIT 1
                """, root.Partition, root.Actor, root.RetainedAfter, upper)
            : FormattableStringFactory.Create($$"""
                /* playback scoped retained bound */
                SELECT "Ordinal" FROM "FoundationJournalPlaybackScopes"
                WHERE "Partition" = {0} AND "Actor" = {1} AND "Scope" = {2} AND "Sequence" > {3} AND "Sequence" <= {4}
                ORDER BY "Sequence" {{direction}} LIMIT 1
                """, root.Partition, root.Actor, scope, root.RetainedAfter, upper);
    }

    private static FormattableString PlaybackRankRange(RootPlaybackStatements statements, PlaybackRoot root, string? scope, long from,
        long through, long upper, int limit) =>
        scope is null
            ? FormattableStringFactory.Create(PlaybackRowsSql + """

                AND "Ordinal" BETWEEN {2} AND {3} AND "Sequence" > {4} AND "Sequence" <= {5}
                ORDER BY "Ordinal" LIMIT {6}
                """, root.Partition, root.Actor, from, through, root.RetainedAfter, upper, limit)
            : FormattableStringFactory.Create(ScopedPlaybackRowsSql(statements) + """

                AND member."Ordinal" BETWEEN {3} AND {4} AND member."Sequence" > {5} AND member."Sequence" <= {6}
                ORDER BY member."Ordinal" LIMIT {7}
                """, root.Partition, root.Actor, scope, from, through, root.RetainedAfter, upper, limit);
}
