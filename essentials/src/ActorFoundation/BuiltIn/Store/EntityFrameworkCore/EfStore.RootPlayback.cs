using System.Runtime.CompilerServices;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal const string PlaybackName = "elsa_engine_playback_activity";
    private const string PlaybackInvalidName = "elsa_engine_playback_gap";

    private sealed record PlaybackRoot(int Partition, string Actor, long RetainedAfter, long Latest, long? LastRecordedAt);
    private sealed record PlaybackOrdinal(long Ordinal);
    private sealed record PlaybackInvalid(long Sequence);
    private sealed record PlaybackRow(string Activity, long Ordinal, long Sequence, long Revision, int CommitOrdinal,
        string Observation, long RecordedAt);
    private const string PlaybackRowsSql = """
        SELECT "Activity", "Ordinal", "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt"
        FROM "elsa_engine_playback_activity" WHERE "Partition" = {0} AND "Actor" = {1}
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
                    COALESCE((SELECT "FirstSequence" - 1 FROM "elsa_engine_journal" s
                        WHERE s."Partition" = birth."Partition" AND s."Actor" = birth."Actor"
                        ORDER BY s."LastSequence" LIMIT 1), 0) AS "RetainedAfter",
                    COALESCE((SELECT "LastSequence" FROM "elsa_engine_journal" s
                        WHERE s."Partition" = birth."Partition" AND s."Actor" = birth."Actor"
                        ORDER BY s."LastSequence" DESC LIMIT 1), 0) AS "Latest",
                    (SELECT "RecordedAt" FROM "elsa_engine_journal" s
                        WHERE s."Partition" = birth."Partition" AND s."Actor" = birth."Actor"
                        ORDER BY s."LastSequence" DESC LIMIT 1) AS "LastRecordedAt"
                FROM "elsa_engine_root" birth JOIN "elsa_engine_actor" i ON i."Partition" = birth."Partition"
                    AND i."Id" = birth."Actor" AND i."Reference" = birth."Reference"
                    AND i."Tenant" = birth."Tenant"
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
                SELECT "Sequence" FROM "elsa_engine_playback_gap"
                WHERE "Partition" = {root.Partition} AND "Actor" = {root.Actor}
                    AND "Sequence" > {root.RetainedAfter} AND "Sequence" <= {upper}
                ORDER BY "Sequence" LIMIT 1
                """);
            if (invalid.Length != 0)
                return Result(ActorPlaybackAvailability.Unavailable, "occurrence-observation-unknown");

            var scope = query.Activity;
            PlaybackRow? composite = null;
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
                    SELECT "Sequence" FROM "elsa_engine_playback_scope"
                    WHERE "Partition" = {root.Partition} AND "Actor" = {root.Actor} AND "Scope" = {UnknownScope}
                        AND "Sequence" > {root.RetainedAfter} AND "Sequence" <= {upper}
                    ORDER BY "Sequence" LIMIT 1
                    """);
                if (unknown.Length != 0)
                    return Result(ActorPlaybackAvailability.Unavailable, "scope-ancestry-unknown");
                // The composite activity is the first of its scope, and the scope's rows follow it.
                composite = scoped with { Ordinal = 0 };
            }

            var first = composite is not null ? new(0) :
                (await ReadRowsAsync<PlaybackOrdinal>(PlaybackOrdinalBound(root, scope, upper, last: false))).SingleOrDefault();
            if (first is null)
                return Result(ActorPlaybackAvailability.Unavailable, "occurrence-recording-unavailable");
            var last = ((await ReadRowsAsync<PlaybackOrdinal>(PlaybackOrdinalBound(root, scope, upper, last: true))).SingleOrDefault() ?? first).Ordinal;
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
            if (composite is not null && from == 0) rows = [composite, .. rows];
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
                member.Activity == scopeId ? new(0) :
                (await ReadRowsAsync<PlaybackOrdinal>($"""
                    SELECT "Ordinal" FROM "elsa_engine_playback_scope" WHERE "Partition" = {root.Partition}
                        AND "Actor" = {root.Actor} AND "Scope" = {scopeId} AND "Sequence" = {member.Sequence}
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
