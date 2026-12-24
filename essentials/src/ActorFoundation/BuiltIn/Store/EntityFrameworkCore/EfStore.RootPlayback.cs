using System.Runtime.CompilerServices;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal const string PlaybackName = "FoundationJournalPlayback";
    private const string PlaybackInvalidName = "FoundationJournalPlaybackInvalid";

    internal static readonly string TimestampRange = FormattableString.Invariant(
        $"BETWEEN {DateTimeOffset.MinValue.ToUnixTimeMilliseconds()} AND {DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()}");
    private const string PlaybackFields = "'NativeStructure', 'Kind', 'At', 'Frame', 'Node', 'Parent'";
    private const string PlaybackDiagnosticFields = "'Code', 'Message', 'Open', 'Severity', 'Details'";

    // The history audit's independent SQL (EfStore.RootHistoryAudit.cs): NEW is the sequenced
    // journal row being checked. The Native writer reserves version 1 JSON objects for structural facts. Public authored
    // diagnostics remain JSON strings. Select one eligible first observation per exact execution in commit order.
    private static string PlaybackFirstRows(string entriesSql) => $"""
        SELECT NEW."Partition", NEW."Actor", NEW."Position", fresh."Activity",
            COALESCE((SELECT "Ordinal" FROM "{PlaybackName}" prior
                WHERE prior."Partition" = NEW."Partition" AND prior."Actor" = NEW."Actor" AND prior."Sequence" < NEW."FirstSequence" 
                ORDER BY "Sequence" DESC LIMIT 1), -1) + ROW_NUMBER() OVER (ORDER BY fresh."Slot"),
            NEW."FirstSequence" + fresh."Slot", NEW."Revision", fresh."Slot", fresh."Observation", NEW."RecordedAt"
        FROM (
            SELECT observation.*, ROW_NUMBER() OVER (PARTITION BY "Activity" ORDER BY "Slot") AS "First"
            FROM ({entriesSql}) observation
            WHERE observation."Disposition" = 1
        ) fresh
        WHERE fresh."First" = 1 AND NOT EXISTS (
            SELECT 1 FROM "{PlaybackName}" existing WHERE existing."Partition" = NEW."Partition"
                AND existing."Actor" = NEW."Actor" AND existing."Activity" = fresh."Activity" AND existing."Sequence" < NEW."FirstSequence" )
        """;

    private static string PlaybackInvalidRows(string observations) => $"""
        SELECT NEW."Partition", NEW."Actor", NEW."Position", NEW."FirstSequence" + MIN(invalid."Slot")
        FROM ({observations}) invalid WHERE invalid."Disposition" = 2
        HAVING COUNT(*) > 0
        """;

    internal const string PlaybackRawRow = """
        j."Partition" = NEW."Partition" AND j."Position" = NEW."Position"
            AND j."Instance" = NEW."Actor" AND j."Revision" = NEW."Revision"
        """;

    internal static string PlaybackObservations(string cells, Func<string, string> type, Func<string, string> value,
        string number, string text, string timestamp, string objectFields, string projection, bool sqlite)
    {
        var markerType = type("NativeStructure");
        var kind = value("Kind");
        var frame = $"({type("Frame")} = '{text}' AND length({value("Frame")}) > 0)";
        var node = $"({type("Node")} = '{text}' AND length({value("Node")}) > 0)";
        string Null(string field) => $"COALESCE({type(field)}, 'null') = 'null'";
        var outcome = $"{kind} IN ('2', '3', '4', '5')";
        var diagnostic = $"{kind} IN ('6', '7')";
        var activity = $"{frame} AND {node} AND COALESCE({type("Parent")}, 'null') IN ('{text}', 'null')";
        var open = type("Open");
        var booleanTypes = sqlite ? "'true', 'false'" : "'boolean'";
        var falseValue = sqlite ? "0" : "false";
        var details = type("Details");
        var detailFields = sqlite
            ? "json_each(CASE WHEN json_type(cell, '$.Details') = 'object' THEN json_extract(cell, '$.Details') ELSE json_object() END)"
            : "json_each(CASE WHEN json_typeof(cell->'Details') = 'object' THEN cell->'Details' ELSE json_build_object() END)";
        var detailType = sqlite ? "detail.type" : "json_typeof(detail.value)";
        var diagnosticShape = $"""
            ({type("Code")} = '{text}' AND length({value("Code")}) > 0
                AND COALESCE({type("Message")}, 'null') IN ('{text}', 'null')
                AND COALESCE({type("Severity")}, 'null') IN ('{text}', 'null')
                AND ({open} IS NULL OR {open} IN ({booleanTypes}))
                AND COALESCE({details}, 'null') IN ('object', 'null')
                AND NOT EXISTS (SELECT 1 FROM {detailFields} detail WHERE {detailType} NOT IN ('{text}', 'null'))
                AND ({kind} = '6' OR ({type("Message")} = '{text}' AND {value("Severity")} IN ('Information', 'Warning')
                    AND ({open} IS NULL OR {value("Open")} = '{falseValue}'))))
            """;
        return $"""
            SELECT "Slot", {value("Frame")} AS "Activity", {projection} AS "Observation",
                CASE WHEN {markerType} IS NULL THEN 0
                    WHEN {markerType} = '{number}' AND {value("NativeStructure")} = '1' AND {type("Kind")} = '{number}'
                        AND {timestamp} AND NOT EXISTS (
                            SELECT 1 FROM {objectFields} field WHERE field.key IN ({PlaybackFields})
                                OR ({diagnostic} AND field.key IN ({PlaybackDiagnosticFields}))
                            GROUP BY field.key HAVING COUNT(*) > 1)
                        AND (
                            ({kind} IN ('0', '-0') AND {Null("Frame")} AND {Null("Node")} AND {Null("Parent")}) OR
                            ({kind} = '1' AND {frame} AND {Null("Node")} AND {Null("Parent")}) OR
                            ({outcome} AND {activity}) OR
                            ({diagnostic} AND {activity} AND {diagnosticShape}))
                        THEN CASE WHEN {outcome} THEN 1 ELSE 0 END
                    ELSE 2 END AS "Disposition"
            FROM ({cells}) parsed
            """;
    }

    private sealed record PlaybackRoot(int Partition, string Actor, long RetainedAfter, long Latest, long? LastRecordedAt);
    private sealed record PlaybackOrdinal(long Ordinal);
    private sealed record PlaybackInvalid(long Sequence);
    private sealed record PlaybackRow(string Activity, long Ordinal, long Sequence, long Revision, int CommitOrdinal,
        string Observation, long RecordedAt);
    private const string PlaybackRowsSql = """
        SELECT "Activity", "Ordinal", "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt"
        FROM "FoundationJournalPlayback" WHERE "Partition" = {0} AND "Actor" = {1}
        """;

    internal async Task<ActorPlaybackPage?> ReadRootPlaybackAsync(string tenant, string reference, ActorPlaybackQuery query,
        CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, 100);
        if (query.Position < 0 || query.UpperSequence < 0 || query.RetainedAfterSequence < 0)
            throw new ArgumentOutOfRangeException(nameof(query));
        await using var db = create();
        if (Engine is not null)
            throw new NotSupportedException("This store does not carry the playback projection.");
        if (query.IncludeDescendants && query.Activity is null)
            throw new ArgumentException("Descendant playback requires an exact activity scope.", nameof(query));
        var statements = RootPlaybackStatements.For(db);
        return await statements.ReadPageAsync(db, ReadAsync, token);

        async Task<ActorPlaybackPage?> ReadAsync(long asOf)
        {
            var roots = await ReadRowsAsync<PlaybackRoot>($"""
                /* playback root bounds */
                SELECT birth."Partition", birth."Actor",
                    COALESCE((SELECT "FirstSequence" - 1 FROM "FoundationSequencedJournal" s
                        WHERE s."Partition" = birth."Partition" AND s."Actor" = birth."Actor"
                        ORDER BY s."LastSequence" LIMIT 1), 0) AS "RetainedAfter",
                    COALESCE((SELECT "LastSequence" FROM "FoundationSequencedJournal" s
                        WHERE s."Partition" = birth."Partition" AND s."Actor" = birth."Actor"
                        ORDER BY s."LastSequence" DESC LIMIT 1), 0) AS "Latest",
                    (SELECT "RecordedAt" FROM "FoundationSequencedJournal" s
                        WHERE s."Partition" = birth."Partition" AND s."Actor" = birth."Actor"
                        ORDER BY s."LastSequence" DESC LIMIT 1) AS "LastRecordedAt"
                FROM "FoundationRootBirths" birth JOIN "Instances" i ON i."Partition" = birth."Partition"
                    AND i."Id" = birth."Actor" AND i."FoundationReference" = birth."Reference"
                    AND i."FoundationTenant" = birth."Tenant"
                WHERE birth."Tenant" = {tenant} AND birth."Reference" = {reference} AND birth."Creation" = 1 AND NOT i."Retired"
                """);
            var root = roots.SingleOrDefault();
            if (root is null) return null;
            var upper = query.UpperSequence ?? root.Latest;
            ActorPlaybackPage Result(ActorPlaybackAvailability state, string reason) =>
                new(state, reason, root.Latest, upper, root.RetainedAfter, root.LastRecordedAt, null, null, [], asOf);
            if (upper > root.Latest || query.RetainedAfterSequence is { } retained && retained != root.RetainedAfter)
                return Result(ActorPlaybackAvailability.Invalidated, "retained-range-changed");
            var invalid = await ReadRowsAsync<PlaybackInvalid>($"""
                SELECT "Sequence" FROM "FoundationJournalPlaybackInvalid"
                WHERE "Partition" = {root.Partition} AND "Actor" = {root.Actor}
                    AND "Sequence" > {root.RetainedAfter} AND "Sequence" <= {upper}
                ORDER BY "Sequence" LIMIT 1
                """);
            if (invalid.Length != 0)
                return Result(ActorPlaybackAvailability.Unavailable, "occurrence-observation-unknown");

            var scope = query.Activity;
            PlaybackOrdinal? scopeStart = null;
            if (scope is not null)
            {
                var scoped = await FindMemberAsync(scope);
                if (scoped is null) return Result(ActorPlaybackAvailability.Unavailable, "scope-unavailable");
                if (!query.IncludeDescendants)
                {
                    if (query.Anchor is { } exact && exact != scope)
                        return Result(ActorPlaybackAvailability.TargetUnavailable, "anchor-outside-scope");
                    if (query.Position is > 0)
                        return Result(ActorPlaybackAvailability.TargetUnavailable, "position-outside-range");
                    return Available(1, 0, [Entry(scoped, 0, null, null)]);
                }

                var unknown = await ReadRowsAsync<PlaybackInvalid>($"""
                    /* playback scoped ancestry */
                    SELECT "Sequence" FROM "FoundationJournalPlaybackScopes"
                    WHERE "Partition" = {root.Partition} AND "Actor" = {root.Actor} AND "Known" = 0
                        AND "Sequence" > {root.RetainedAfter} AND "Sequence" <= {upper}
                    ORDER BY "Sequence" LIMIT 1
                    """);
                if (unknown.Length != 0)
                    return Result(ActorPlaybackAvailability.Unavailable, "scope-ancestry-unknown");
                scopeStart = await FindScopedOrdinalAsync(scope, scoped)
                    ?? throw new StoreFormatException("The playback index is missing its scope's first occurrence.");
            }

            var first = scopeStart ?? (await ReadRowsAsync<PlaybackOrdinal>(PlaybackOrdinalBound(root, scope, upper, last: false))).SingleOrDefault();
            if (first is null)
                return Result(ActorPlaybackAvailability.Unavailable, "occurrence-recording-unavailable");
            var last = (await ReadRowsAsync<PlaybackOrdinal>(PlaybackOrdinalBound(root, scope, upper, last: true))).Single().Ordinal;
            var count = checked(last - first.Ordinal + 1);
            var selected = query.Position ?? 0;
            if (query.Anchor is { } anchor)
            {
                var target = await FindMemberAsync(anchor);
                if (target is null) return Result(ActorPlaybackAvailability.TargetUnavailable, "anchor-outside-range");
                var ordinal = scope is null ? new PlaybackOrdinal(target.Ordinal) : await FindScopedOrdinalAsync(scope, target);
                if (ordinal is null) return Result(ActorPlaybackAvailability.TargetUnavailable, "anchor-outside-scope");
                selected = ordinal.Ordinal - first.Ordinal;
            }
            if (selected < 0 || selected >= count)
                return Result(ActorPlaybackAvailability.TargetUnavailable, "position-outside-range");
            var start = first.Ordinal + Math.Min(Math.Max(0, count - query.Limit), Math.Max(0, selected - query.Limit / 2));
            var end = Math.Min(last, start + query.Limit - 1);
            var from = Math.Max(first.Ordinal, start - 1);
            var through = Math.Min(last, end + 1);
            var rankRange = PlaybackRankRange(statements, root, scope, from, through, upper, query.Limit + 2);
            var rows = await ReadRowsAsync<PlaybackRow>(rankRange);
            if (rows.Length != through - from + 1 || rows.Where((row, index) => row.Ordinal != from + index).Any())
                throw new StoreFormatException("The playback index has an incomplete occurrence range.");
            var items = rows.Select((row, index) => Entry(row, row.Ordinal - first.Ordinal,
                    index == 0 ? null : rows[index - 1].Activity, index == rows.Length - 1 ? null : rows[index + 1].Activity))
                .Where((_, index) => rows[index].Ordinal >= start && rows[index].Ordinal <= end).ToArray();
            return Available(count, selected, items);

            // Seek the exact activity key first. Testing retained bounds on that one row keeps a
            // provider from choosing the range index and scanning the frozen prefix for an anchor.
            async Task<PlaybackRow?> FindMemberAsync(string activity) =>
                (await ReadRowsAsync<PlaybackRow>(FormattableStringFactory.Create(
                    PlaybackRowsSql + """ AND "Activity" = {2} LIMIT 2""",
                    root.Partition, root.Actor, activity))).SingleOrDefault() is { } row &&
                    row.Sequence > root.RetainedAfter && row.Sequence <= upper ? row : null;

            async Task<PlaybackOrdinal?> FindScopedOrdinalAsync(string scopeId, PlaybackRow member) =>
                (await ReadRowsAsync<PlaybackOrdinal>($"""
                    SELECT "Ordinal" FROM "FoundationJournalPlaybackScopes" WHERE "Partition" = {root.Partition}
                        AND "Actor" = {root.Actor} AND "Scope" = {scopeId} AND "Activity" = {member.Activity}
                        AND "Sequence" = {member.Sequence}
                    """)).SingleOrDefault();

            ActorPlaybackPage Available(long total, long target, IReadOnlyList<ActorPlaybackEntry> items) =>
                new(ActorPlaybackAvailability.Available, null, root.Latest, upper, root.RetainedAfter, root.LastRecordedAt,
                    total, target, items, asOf);
        }

        Task<T[]> ReadRowsAsync<T>(FormattableString query) where T : class => db.Database.SqlQuery<T>(query).ToArrayAsync(token);

        static ActorPlaybackEntry Entry(PlaybackRow row, long position, string? previous, string? next) =>
            new(position, row.Sequence, row.Revision, row.CommitOrdinal, row.Observation, row.RecordedAt, previous, next);
    }
}
