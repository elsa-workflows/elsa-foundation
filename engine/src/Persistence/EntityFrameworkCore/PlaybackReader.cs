using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.PlaybackWriter;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class ReadStore
{
    /// <summary>
    /// Reads in which order the activities of a workflow ran, or those inside one composite activity. A page stays the same while the workflow goes
    /// on, because its caller repeats the last number of the journal that the first page covered.
    /// </summary>
    private sealed class PlaybackReader(Snapshot snapshot, JournalWindow workflow)
    {
        private IQueryable<PlaybackActivityEntity> Activities { get; } = snapshot.Engine.Set<PlaybackActivityEntity>().AsNoTracking()
            .Where(row => row.Partition == workflow.Partition && row.Actor == workflow.Id);

        private IQueryable<PlaybackScopeEntity> Scopes { get; } = snapshot.Engine.Set<PlaybackScopeEntity>()
            .Where(row => row.Partition == workflow.Partition && row.Actor == workflow.Id);

        internal async Task<ActorPlaybackPage> ReadAsync(ActorPlaybackQuery query, CancellationToken token)
        {
            var latest = workflow.Last ?? 0;
            var range = new JournalRange(workflow.First is { } earliest ? earliest - 1 : 0, query.UpperSequence ?? latest);
            if (range.Upper > latest || query.RetainedAfterSequence is { } retained && retained != range.After)
                return Refuse(ActorPlaybackAvailability.Invalidated, "retained-range-changed");
            if (await snapshot.Engine.Set<PlaybackGapEntity>().AnyAsync(row => row.Partition == workflow.Partition && row.Actor == workflow.Id &&
                    row.Sequence > range.After && row.Sequence <= range.Upper, token))
                return Refuse(ActorPlaybackAvailability.Unavailable, "occurrence-observation-unknown");

            PlaybackActivityEntity? composite = null;
            if (query.Activity is { } scope)
            {
                composite = await FindAsync(scope, range, token);
                if (composite is null) return Refuse(ActorPlaybackAvailability.Unavailable, "scope-unavailable");
                if (!query.IncludeDescendants)
                    return query.Anchor is { } other && other != scope ? Refuse(ActorPlaybackAvailability.TargetUnavailable, "anchor-outside-scope")
                        : query.Position is > 0 ? Refuse(ActorPlaybackAvailability.TargetUnavailable, "position-outside-range")
                        : Page(1, 0, [Entry(composite, 0, null, null)]);
                if (await Scopes.AnyAsync(row => row.Scope == UnknownScope && row.Sequence > range.After && row.Sequence <= range.Upper, token))
                    return Refuse(ActorPlaybackAvailability.Unavailable, "scope-ancestry-unknown");
            }

            // The composite activity is the first of its scope and has no row there, so that the rows of a scope start at 1.
            var places = composite is null ? Activities.Select(row => new Place { Ordinal = row.Ordinal, Sequence = row.Sequence })
                : Scopes.Where(row => row.Scope == composite.Activity).Select(row => new Place { Ordinal = row.Ordinal, Sequence = row.Sequence });
            places = places.Where(place => place.Sequence > range.After && place.Sequence <= range.Upper);
            var first = composite is not null ? 0 : await places.OrderBy(place => place.Sequence).Select(place => (long?)place.Ordinal).FirstOrDefaultAsync(token);
            if (first is not { } start) return Refuse(ActorPlaybackAvailability.Unavailable, "occurrence-recording-unavailable");
            var last = await places.OrderByDescending(place => place.Sequence).Select(place => (long?)place.Ordinal).FirstOrDefaultAsync(token) ?? start;
            var count = last - start + 1;

            var selected = query.Position ?? 0;
            if (query.Anchor is { } anchor)
            {
                if (await FindAsync(anchor, range, token) is not { } target) return Refuse(ActorPlaybackAvailability.TargetUnavailable, "anchor-outside-range");
                var ordinal = target.Activity == composite?.Activity ? 0
                    : await places.Where(place => place.Sequence == target.Sequence).Select(place => (long?)place.Ordinal).SingleOrDefaultAsync(token);
                if (ordinal is null) return Refuse(ActorPlaybackAvailability.TargetUnavailable, "anchor-outside-scope");
                selected = ordinal.Value - start;
            }
            if (selected < 0 || selected >= count) return Refuse(ActorPlaybackAvailability.TargetUnavailable, "position-outside-range");

            // The page also names the activities just before and after it.
            var from = Math.Min(Math.Max(0, count - query.Limit), Math.Max(0, selected - query.Limit / 2));
            var through = Math.Min(count, from + query.Limit) - 1;
            var (before, beyond) = (Math.Max(0, from - 1), Math.Min(count - 1, through + 1));
            var rows = await ReadRowsAsync(places, start + before, start + beyond, token);
            if (composite is not null && before == 0) rows.Add(0, composite);
            if (rows.Count != beyond - before + 1) throw new StoreFormatException("The playback index lacks an activity of the page.");
            return Page(count, selected, [.. Enumerable.Range(0, (int)(through - from + 1)).Select(index => index + from).Select(position =>
                Entry(rows[start + position], position, rows.GetValueOrDefault(start + position - 1)?.Activity, rows.GetValueOrDefault(start + position + 1)?.Activity))]);

            ActorPlaybackPage Refuse(ActorPlaybackAvailability state, string reason) =>
                new(state, reason, latest, range.Upper, range.After, null, null, [], snapshot.Now);

            ActorPlaybackPage Page(long total, long target, IReadOnlyList<ActorPlaybackEntry> items) =>
                new(ActorPlaybackAvailability.Available, null, latest, range.Upper, range.After, total, target, items, snapshot.Now);
        }

        private async Task<PlaybackActivityEntity?> FindAsync(string activity, JournalRange range, CancellationToken token) =>
            await Activities.SingleOrDefaultAsync(row => row.Activity == activity, token) is { } row && row.Sequence > range.After && row.Sequence <= range.Upper
                ? row : null;

        /// <summary>The activities at the ordinals from <paramref name="first"/> to <paramref name="last"/>, by ordinal.</summary>
        private async Task<Dictionary<long, PlaybackActivityEntity>> ReadRowsAsync(IQueryable<Place> places, long first, long last, CancellationToken token)
        {
            // The order makes SQLite use the index on the ordinal, and not the one on the sequence, which it would read to the end.
            var ordinals = await places.Where(place => place.Ordinal >= first && place.Ordinal <= last).OrderBy(place => place.Ordinal)
                .ToDictionaryAsync(place => place.Sequence, place => place.Ordinal, token);
            var sequences = ordinals.Keys.ToArray();
            return await Activities.Where(row => sequences.Contains(row.Sequence)).ToDictionaryAsync(row => ordinals[row.Sequence], token);
        }

        private static ActorPlaybackEntry Entry(PlaybackActivityEntity row, long position, string? previous, string? next) =>
            new(position, row.Sequence, row.Revision, row.CommitOrdinal, row.Observation, row.RecordedAt, previous, next);

        /// <summary>The numbers of the journal that a page covers: those after <paramref name="After"/> up to <paramref name="Upper"/>.</summary>
        private sealed record JournalRange(long After, long Upper);

        /// <summary>The place of an activity in the order in which the activities ran.</summary>
        private sealed class Place
        {
            public required long Ordinal { get; init; }
            public required long Sequence { get; init; }
        }
    }
}
