namespace Kernel.EntityFramework;

/// <summary>
/// Group commit, leader/follower (#6350 item 3). A step that finds a free place among the <see cref="InFlight"/> commits
/// commits at once, alone, so a host under light load sees no added latency. Steps that arrive while every place is taken
/// wait; when a commit returns, the oldest waiter leads the next group with every waiting step of the same key, up to
/// <see cref="MaxStarts"/> starts. There is no wait window: a group is what queued while the places were taken.
/// </summary>
/// <remarks>
/// The group knows no engine and no row. The store gives each step its key, how to commit it alone, and how to commit a
/// group of steps as one write (<see cref="CommitGroupStep.Merge"/>). A group is all-or-nothing: when the merged write
/// does not land, nothing of it was committed, and each member then commits alone on the path it would have taken
/// without the group, which gives the member its own answer. An outcome that is not known (the connection failed around
/// the COMMIT), or a cancellation, is reported to every member, and each owner recovers as it would alone.
/// </remarks>
internal sealed class CommitGroup(int maxStarts = CommitGroup.DefaultMaxStarts, int inFlight = CommitGroup.DefaultInFlight)
{
    internal const int DefaultMaxStarts = 64;

    /// <summary>
    /// Two in flight, measured on PostgreSQL with four local owners (#6350): one in flight formed larger groups and took
    /// about an eighth less database CPU per workflow than two, but the owners took turns, which cost about a quarter of
    /// the throughput at 8 and 32 callers. Two keep the throughput of owners that commit on their own and still group what
    /// queues behind them.
    /// </summary>
    internal const int DefaultInFlight = 2;

    /// <summary>How many group commits may be in flight at once. A step that finds one of them free commits at once.</summary>
    internal int InFlight { get; } = inFlight > 0 ? inFlight : throw new ArgumentOutOfRangeException(nameof(inFlight));

    /// <summary>The most starts one group commit takes.</summary>
    internal int MaxStarts { get; } = maxStarts > 0 ? maxStarts : throw new ArgumentOutOfRangeException(nameof(maxStarts));

    private readonly object _gate = new();
    private readonly List<CommitGroupStep> _waiting = [];
    private int _running;
    private long _groups, _grouped, _alone;
    // Landed commits by their starts (1, 2, 3-4, 5-8, 9-16, 17-32, 33-64, 65+) and merged writes by their steps (2..8, 9+).
    private readonly long[] _startsPerCommit = new long[8];
    private readonly long[] _stepsPerGroup = new long[9];

    /// <summary>
    /// Diagnostics: merged writes of two or more steps, the steps they took, and steps committed alone. A merged write
    /// counts once it returns, landed, or with an outcome not known (cancelled included); <see cref="Sizes"/> counts only
    /// what landed.
    /// </summary>
    internal (long Groups, long GroupedSteps, long AloneSteps) Counts =>
        (Interlocked.Read(ref _groups), Interlocked.Read(ref _grouped), Interlocked.Read(ref _alone));

    /// <summary>
    /// Diagnostics: landed commits by how many starts they took (buckets 1, 2, 3-4, 5-8, 9-16, 17-32, 33-64, 65+), and
    /// merged writes by how many steps they took (index 0 is unused, 1 holds 2 steps, ..., 8 holds 9 or more).
    /// </summary>
    internal (long[] StartsPerCommit, long[] StepsPerGroup) Sizes
    {
        get { lock (_gate) return ([.. _startsPerCommit], [.. _stepsPerGroup]); }
    }

    /// <summary>Diagnostics: the steps waiting for the commit in flight.</summary>
    internal int Waiting
    {
        get { lock (_gate) return _waiting.Count; }
    }

    internal async ValueTask<Committed?> CommitAsync(CommitGroupStep step)
    {
        bool lead;
        lock (_gate)
        {
            lead = _running < InFlight;
            if (lead) _running++;
            else _waiting.Add(step);
        }
        if (lead)
        {
            await RunAsync([step]);
            return await step.Result.Task;
        }
        // A waiter that is cancelled before a group takes it leaves the queue. Once taken, the group decides.
        await using var leave = step.Token.Register(() =>
        {
            bool removed;
            lock (_gate) removed = _waiting.Remove(step);
            if (removed) step.Result.TrySetCanceled(step.Token);
        });
        return await step.Result.Task;
    }

    private async Task RunAsync(List<CommitGroupStep> group)
    {
        // A group answers every member and frees its place, whatever fails: the next group runs detached, where an
        // escaped exception would leave its members waiting and the place taken.
        try { await CommitGroupAsync(group); }
        catch (Exception error)
        {
            foreach (var step in group) step.Result.TrySetException(error);
        }
        List<CommitGroupStep> next;
        lock (_gate)
        {
            if (_waiting.Count == 0)
            {
                _running--;
                return;
            }
            next = Take();
        }
        // The next group runs on its own, so the step that led this one returns to its owner now.
        _ = Task.Run(() => RunAsync(next));
    }

    // Under the gate: the oldest waiting step and every later one of its key, in arrival order, up to MaxStarts.
    private List<CommitGroupStep> Take()
    {
        var key = _waiting[0].Key;
        var group = new List<CommitGroupStep>();
        var starts = 0;
        for (var i = 0; i < _waiting.Count; i++)
        {
            var step = _waiting[i];
            if (!Equals(step.Key, key) || group.Count > 0 && starts + step.Starts > MaxStarts) continue;
            group.Add(step);
            starts += step.Starts;
            _waiting.RemoveAt(i--);
        }
        return group;
    }

    private async Task CommitGroupAsync(List<CommitGroupStep> group)
    {
        if (group.Count > 1)
        {
            IReadOnlyList<Committed>? landed;
            try { landed = await group[0].Merge(group); }
            catch (Exception error) when (error is OperationCanceledException || error is StoreException { Failure: Failure.Unknown })
            {
                // Cancelled, or the group may have landed: every member hears it and recovers as it would alone.
                Count(group.Count);
                foreach (var step in group) step.Result.TrySetException(error);
                return;
            }
            catch (Exception)
            {
                // Definite or transient, or a shape the merged write refused before it wrote: nothing was committed.
                landed = null;
            }
            if (landed is not null)
            {
                Count(group.Count);
                if (landed.Count != group.Count)
                {
                    // The merged write answered for another number of members, so no share can be trusted, and it may have landed.
                    var unknown = new StoreException(Failure.Unknown,
                        $"a group commit of {group.Count} steps returned {landed.Count} shares");
                    foreach (var step in group) step.Result.TrySetException(unknown);
                    return;
                }
                Landed(group.Sum(step => step.Starts), group.Count);
                for (var i = 0; i < group.Count; i++) group[i].Result.TrySetResult(landed[i]);
                return;
            }
        }
        // Alone: one step, or the members of a group that did not land or could not merge, each on its own path in turn.
        foreach (var step in group)
        {
            Interlocked.Increment(ref _alone);
            try
            {
                var committed = await step.Alone();
                if (committed is { Landed: true }) Landed(step.Starts, 1);
                step.Result.TrySetResult(committed);
            }
            catch (Exception error) { step.Result.TrySetException(error); }
        }
    }

    private void Landed(int starts, int steps)
    {
        lock (_gate)
        {
            _startsPerCommit[Math.Min(7, starts <= 1 ? 0 : (int)Math.Ceiling(Math.Log2(starts)))]++;
            if (steps > 1) _stepsPerGroup[Math.Min(8, steps - 1)]++;
        }
    }

    private void Count(int steps)
    {
        Interlocked.Increment(ref _groups);
        Interlocked.Add(ref _grouped, steps);
    }
}

/// <summary>
/// One step offered to a <see cref="CommitGroup"/>: its grouping key, its number of starts, how it commits alone, and how
/// a group led by it commits as one write. <see cref="Merge"/> returns each member's share in group order, or null when
/// the group cannot be written as one or did not land (nothing was committed).
/// </summary>
internal sealed class CommitGroupStep(object key, int starts, CancellationToken token, Func<ValueTask<Committed?>> alone,
    Func<IReadOnlyList<CommitGroupStep>, ValueTask<IReadOnlyList<Committed>?>> merge, object payload)
{
    internal object Key { get; } = key;
    internal int Starts { get; } = starts;
    internal CancellationToken Token { get; } = token;
    internal Func<ValueTask<Committed?>> Alone { get; } = alone;
    internal Func<IReadOnlyList<CommitGroupStep>, ValueTask<IReadOnlyList<Committed>?>> Merge { get; } = merge;
    /// <summary>The store's own description of the step, which only its <see cref="Merge"/> reads.</summary>
    internal object Payload { get; } = payload;
    internal TaskCompletionSource<Committed?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
