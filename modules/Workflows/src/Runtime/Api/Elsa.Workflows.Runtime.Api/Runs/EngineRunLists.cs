using System.Globalization;
using Elsa.Workflows.Engine.Serving;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Runtime.Api;

/// <summary>Reads one or more of the foundation's newest-first run lists as one newest-first list. No run is in two of the lists at a time.</summary>
/// <remarks>
/// A run can move to another list between two reads, for example when it faults. It is then newer than the runs already
/// taken, so the position keeps the time of the last one, and what is newer waits for a new read from the start.
/// The time is readable, also when the caller may not see that run. It tells no more than that some run of the tenant changed then.
/// </remarks>
internal sealed class EngineRunLists
{
    private const char Separator = '~';
    private const string Ended = "end";

    private readonly List[] _lists;
    private long? _lastTaken;
    private int _reads;

    private EngineRunLists(List[] lists, long? lastTaken) => (_lists, _lastTaken) = (lists, lastTaken);

    /// <summary>Opens the lists at the start, or at a <see cref="Position"/> that an earlier read of the same lists returned.</summary>
    internal static EngineRunLists Open(EngineRuns runs, IReadOnlyList<ActorQuery> filters, string? position)
    {
        if (position is null)
            return new([.. filters.Select(filter => new List(runs, filter, position: "", newest: null))], lastTaken: null);
        var parts = position.Split(Separator);
        long? lastTaken = long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var time) ? time : null;
        if (parts.Length != filters.Count + 1 || lastTaken is null && parts[0].Length > 0)
            throw new ArgumentException("The cursor does not match this list of workflow instances.", nameof(position));
        return new([.. filters.Select((filter, index) => new List(runs, filter, parts[index + 1], lastTaken))], lastTaken);
    }

    /// <summary>Where the next read goes on: the time of the last run taken, if any, and a position for each list. Null when every list has ended.</summary>
    internal string? Position => _lists.All(list => list.HasEnded) ? null : string.Join(Separator, [_lastTaken?.ToString(CultureInfo.InvariantCulture), .. _lists.Select(list => list.Position)]);

    /// <summary>The newest run that was not taken yet. Null when there is none, or when finding it takes more than <paramref name="maxReads"/> reads.</summary>
    internal async ValueTask<(ActorView View, WorkflowRunHeader Run)?> TakeNewestAsync(int maxReads, CancellationToken cancellationToken)
    {
        foreach (var list in _lists)
            while (list.Newest is null && !list.HasEnded)
            {
                if (_reads++ >= maxReads) return null;
                await list.ReadAsync(cancellationToken);
            }
        if (_lists.Where(list => list.Newest is not null).MaxBy(list => list.Newest!.Value.View.ListedAt) is not { } newest) return null;
        var run = newest.Take();
        _lastTaken = run.View.ListedAt;
        return run;
    }

    private sealed class List(EngineRuns runs, ActorQuery filter, string position, long? newest)
    {
        private Queue<(ActorView View, WorkflowRunHeader Run)> _page = [];
        // Where the list goes on after the page.
        private string _next = position;

        /// <summary>Empty at the start of the list, otherwise the foundation's token, or <see cref="Ended"/>.</summary>
        internal string Position { get; private set; } = position;
        internal bool HasEnded => Position == Ended;
        internal (ActorView View, WorkflowRunHeader Run)? Newest => _page.TryPeek(out var run) ? run : null;

        internal async ValueTask ReadAsync(CancellationToken cancellationToken)
        {
            var page = await runs.ReadPageAsync(filter, _next.Length == 0 ? null : new(_next), cancellationToken);
            // A row that is no published run is null.
            _page = new(page.Items.OfType<(ActorView View, WorkflowRunHeader Run)>().Where(run => newest is null || run.View.ListedAt <= newest));
            _next = page.Next?.Value ?? Ended;
            if (_page.Count == 0) Position = _next;
        }

        internal (ActorView View, WorkflowRunHeader Run) Take()
        {
            var run = _page.Dequeue();
            Position = _page.Count == 0 ? _next : run.View.Continuation!.Value.Value;
            return run;
        }
    }
}
