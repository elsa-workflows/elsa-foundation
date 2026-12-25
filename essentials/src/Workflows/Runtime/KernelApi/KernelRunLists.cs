using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;
using Kernel.WorkflowActor;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>Reads one or more of the foundation's newest-first run lists, which share no run, as one newest-first list.</summary>
internal sealed class KernelRunLists
{
    private const char Separator = '~';
    private const string Ended = "end";

    private readonly List[] _lists;
    private int _reads;

    private KernelRunLists(List[] lists) => _lists = lists;

    /// <summary>Opens the lists at the start, or at a <see cref="Position"/> that an earlier read of the same lists returned.</summary>
    internal static KernelRunLists Open(KernelRuns runs, IReadOnlyList<ActorQuery> filters, string? position)
    {
        var positions = position?.Split(Separator) ?? [.. filters.Select(_ => "")];
        if (positions.Length != filters.Count)
            throw new ArgumentException("The cursor does not match this list of workflow instances.", nameof(position));
        return new([.. filters.Select((filter, index) => new List(runs, filter, positions[index]))]);
    }

    /// <summary>Where the next read goes on: a position for each list. Null when every list has ended.</summary>
    internal string? Position => _lists.All(list => list.HasEnded) ? null : string.Join(Separator, _lists.Select(list => list.Position));

    /// <summary>The newest run that was not taken yet. Null when there is none, or when finding it takes more than <paramref name="maxReads"/> reads.</summary>
    internal async ValueTask<(ActorView View, WorkflowRunHeader Run)?> TakeNewestAsync(int maxReads, CancellationToken cancellationToken)
    {
        foreach (var list in _lists)
            while (list.Newest is null && !list.HasEnded)
            {
                if (_reads++ >= maxReads) return null;
                await list.ReadAsync(cancellationToken);
            }
        return _lists.Where(list => list.Newest is not null).MaxBy(list => list.Newest!.Value.View.ListedAt)?.Take();
    }

    private sealed class List(KernelRuns runs, ActorQuery filter, string position)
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
            _page = new(page.Items.OfType<(ActorView View, WorkflowRunHeader Run)>());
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
