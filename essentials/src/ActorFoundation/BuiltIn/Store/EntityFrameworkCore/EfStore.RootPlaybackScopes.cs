using System.Runtime.CompilerServices;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal const string PlaybackScopesName = "elsa_engine_playback_scope";

    /// <summary>The scope that lists the activities whose path to the root is unknown. No activity has this name.</summary>
    internal const string UnknownScope = "";

    internal const string ExactPlaybackObservation = """
        p."Partition" = member."Partition" AND p."Actor" = member."Actor" AND p."Sequence" = member."Sequence"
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
                SELECT "Ordinal" FROM "elsa_engine_playback_activity"
                WHERE "Partition" = {0} AND "Actor" = {1} AND "Sequence" > {2} AND "Sequence" <= {3}
                ORDER BY "Sequence" {{direction}} LIMIT 1
                """, root.Partition, root.Actor, root.RetainedAfter, upper)
            : FormattableStringFactory.Create($$"""
                /* playback scoped retained bound */
                SELECT "Ordinal" FROM "elsa_engine_playback_scope"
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
