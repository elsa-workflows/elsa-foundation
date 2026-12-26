using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>
/// The group commit's own rules (CommitGroup.cs, #6350 item 3), without a database: a step that finds a free place commits
/// at once; steps that queue while every place is taken go together, by key and up to the start limit; a group that does not land, or
/// cannot merge, commits each member alone; an unknown outcome or a cancellation reaches every member; a waiter that is
/// cancelled leaves the queue. Run: <c>Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance.dll commit-group</c>.
/// </summary>
internal static class CommitGroupChecks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    internal static async Task<int> RunAsync()
    {
        await AloneAtOnceAsync();
        await SecondPlaceCommitsAtOnceAsync();
        await QueuedStepsGoTogetherAsync();
        await KeysAndLimitSplitGroupsAsync();
        await GroupThatDoesNotLandCommitsAloneAsync(null);
        await GroupThatDoesNotLandCommitsAloneAsync(new StoreException(Failure.Definite, "definite"));
        await GroupThatDoesNotLandCommitsAloneAsync(new StoreException(Failure.Transient, "transient"));
        await UnknownOutcomeReachesEveryMemberAsync(new StoreException(Failure.Unknown, "unknown"));
        await UnknownOutcomeReachesEveryMemberAsync(new OperationCanceledException());
        await ShortMergeResultFailsEveryMemberAsync();
        await CancelledWaiterLeavesAsync();
        Console.WriteLine("ok commit group: placement, grouping, isolation, unknown outcome, short merge result, cancelled waiter");
        return 0;
    }

    // An idle group commits a step alone and at once, without waiting for anything.
    private static async Task AloneAtOnceAsync()
    {
        var group = new CommitGroup();
        var log = new Log();
        var committed = await group.CommitAsync(log.Step("a", "k")).AsTask().WaitAsync(Limit);
        Require(committed is { Landed: true, Now: 1 }, "an idle step commits alone");
        Require(log.Alone.SequenceEqual(["a"]) && log.Merged.Count == 0, "an idle step takes the alone path");
        Require(group.Counts == (0, 0, 1), "one step alone was counted");
    }

    // With two places, a step that arrives while one commit is in flight takes the other at once; the third waits.
    private static async Task SecondPlaceCommitsAtOnceAsync()
    {
        var group = new CommitGroup(inFlight: 2);
        var log = new Log();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = group.CommitAsync(log.Step("a", "k", hold: gate.Task)).AsTask();
        await log.Entered.Task.WaitAsync(Limit);
        var second = group.CommitAsync(log.Step("b", "k", hold: gate.Task)).AsTask();
        var third = group.CommitAsync(log.Step("c", "k")).AsTask();
        await Task.Delay(50);
        Require(group.Waiting == 1 && log.Alone.SequenceEqual(["a", "b"]), "the second step took the free place, the third waits");
        gate.SetResult();
        await Task.WhenAll(first, second, third).WaitAsync(Limit);
        Require(log.Alone.SequenceEqual(["a", "b", "c"]) && group.Counts == (0, 0, 3), "the third step committed once a place was free");
    }

    // Steps that arrive while a commit is in flight wait, and the next group takes all of them in arrival order.
    private static async Task QueuedStepsGoTogetherAsync()
    {
        var group = new CommitGroup(inFlight: 1);
        var log = new Log();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = group.CommitAsync(log.Step("a", "k", hold: gate.Task)).AsTask();
        await log.Entered.Task.WaitAsync(Limit);
        var waiting = new[] { "b", "c", "d" }.Select(name => group.CommitAsync(log.Step(name, "k")).AsTask()).ToArray();
        await Task.Delay(50);
        Require(waiting.All(task => !task.IsCompleted), "steps wait while a commit is in flight");
        gate.SetResult();
        var results = await Task.WhenAll(waiting).WaitAsync(Limit);
        await first.WaitAsync(Limit);
        Require(log.Merged.Count == 1 && log.Merged[0].SequenceEqual(["b", "c", "d"]), "the waiting steps went in one group, in arrival order");
        Require(results.Select(result => result!.Now).SequenceEqual([2L, 3L, 4L]), "each member receives its own share");
        Require(group.Counts == (1, 3, 1), "one group of three and one step alone were counted");
    }

    // A group takes only the oldest waiter's key, and no more starts than its limit; the rest form the next groups.
    private static async Task KeysAndLimitSplitGroupsAsync()
    {
        var group = new CommitGroup(maxStarts: 3, inFlight: 1);
        var log = new Log();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = group.CommitAsync(log.Step("a", "k", hold: gate.Task)).AsTask();
        await log.Entered.Task.WaitAsync(Limit);
        var waiting = new[] { ("b", "k", 2), ("c", "other", 1), ("d", "k", 1), ("e", "k", 1), ("f", "other", 1) }
            .Select(step => group.CommitAsync(log.Step(step.Item1, step.Item2, starts: step.Item3)).AsTask()).ToArray();
        gate.SetResult();
        await Task.WhenAll(waiting).WaitAsync(Limit);
        await first.WaitAsync(Limit);
        var groups = log.Merged.Select(members => string.Concat(members)).Concat(log.Alone.Skip(1)).ToArray();
        Require(groups.SequenceEqual(["bd", "cf", "e"]), $"groups by key and limit, oldest first (were {string.Join(",", groups)})");
    }

    // A group that did not land (null) or failed before it wrote (definite, transient) committed nothing: each member
    // then commits alone and gets its own answer, here one refusal among landed steps.
    private static async Task GroupThatDoesNotLandCommitsAloneAsync(Exception? failure)
    {
        var group = new CommitGroup(inFlight: 1);
        var log = new Log { MergeFailure = failure, MergeLands = false, RefuseAlone = "c" };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = group.CommitAsync(log.Step("a", "k", hold: gate.Task)).AsTask();
        await log.Entered.Task.WaitAsync(Limit);
        var waiting = new[] { "b", "c", "d" }.Select(name => group.CommitAsync(log.Step(name, "k")).AsTask()).ToArray();
        gate.SetResult();
        var results = await Task.WhenAll(waiting).WaitAsync(Limit);
        await first.WaitAsync(Limit);
        Require(log.Alone.SequenceEqual(["a", "b", "c", "d"]), "every member of a group that did not land commits alone");
        Require(results[0] is { Landed: true } && results[1] is null && results[2] is { Landed: true },
            "a member's own refusal reaches only that member");
        Require(group.Counts == (0, 0, 4), "a group that did not land counts its members as alone");
    }

    // An outcome that is not known, or a cancellation, may follow a landed group: every member hears it, none retries alone.
    private static async Task UnknownOutcomeReachesEveryMemberAsync(Exception failure)
    {
        var group = new CommitGroup(inFlight: 1);
        var log = new Log { MergeFailure = failure };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = group.CommitAsync(log.Step("a", "k", hold: gate.Task)).AsTask();
        await log.Entered.Task.WaitAsync(Limit);
        var waiting = new[] { "b", "c" }.Select(name => group.CommitAsync(log.Step(name, "k")).AsTask()).ToArray();
        gate.SetResult();
        foreach (var task in waiting)
        {
            try
            {
                await task.WaitAsync(Limit);
                throw new InvalidOperationException("A member of a group with an unknown outcome must not succeed.");
            }
            catch (Exception error) when (error.GetType() == failure.GetType()) { }
        }
        await first.WaitAsync(Limit);
        Require(log.Alone.SequenceEqual(["a"]), "no member of a group with an unknown outcome commits alone");
    }

    // A merged write that returns fewer shares than members may have landed: every member hears an unknown outcome, none
    // commits alone, and the place is free for the next step (#6492).
    private static async Task ShortMergeResultFailsEveryMemberAsync()
    {
        var group = new CommitGroup(inFlight: 1);
        var log = new Log { MergeShares = 1 };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = group.CommitAsync(log.Step("a", "k", hold: gate.Task)).AsTask();
        await log.Entered.Task.WaitAsync(Limit);
        var waiting = new[] { "b", "c" }.Select(name => group.CommitAsync(log.Step(name, "k")).AsTask()).ToArray();
        gate.SetResult();
        foreach (var task in waiting)
        {
            try
            {
                await task.WaitAsync(Limit);
                throw new InvalidOperationException("A member of a group with a short merge result must not succeed.");
            }
            catch (StoreException error) when (error.Failure == Failure.Unknown) { }
        }
        await first.WaitAsync(Limit);
        var next = await group.CommitAsync(log.Step("d", "k")).AsTask().WaitAsync(Limit);
        Require(next is { Landed: true } && log.Alone.SequenceEqual(["a", "d"]),
            "no member of a short group commits alone, and the next step takes the freed place");
        Require(group.Counts == (1, 2, 2), "the short group counts as a merged write of two steps");
    }

    // A waiter cancelled before a group takes it leaves the queue and is never committed.
    private static async Task CancelledWaiterLeavesAsync()
    {
        var group = new CommitGroup(inFlight: 1);
        var log = new Log();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = group.CommitAsync(log.Step("a", "k", hold: gate.Task)).AsTask();
        await log.Entered.Task.WaitAsync(Limit);
        using var cancel = new CancellationTokenSource();
        var leaving = group.CommitAsync(log.Step("b", "k", token: cancel.Token)).AsTask();
        var staying = group.CommitAsync(log.Step("c", "k")).AsTask();
        cancel.Cancel();
        try
        {
            await leaving.WaitAsync(Limit);
            throw new InvalidOperationException("A cancelled waiter must not be committed.");
        }
        catch (OperationCanceledException) { }
        gate.SetResult();
        await staying.WaitAsync(Limit);
        await first.WaitAsync(Limit);
        Require(!log.Alone.Contains("b") && !log.Merged.SelectMany(members => members).Contains("b"), "the cancelled waiter wrote nothing");
        Require(log.Alone.SequenceEqual(["a", "c"]), "the remaining waiter commits after the cancelled one left");
    }

    private sealed class Log
    {
        private long _clock;
        internal List<string> Alone { get; } = [];
        internal List<string[]> Merged { get; } = [];
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Exception? MergeFailure { get; init; }
        internal bool MergeLands { get; init; } = true;
        internal int? MergeShares { get; init; }
        internal string? RefuseAlone { get; init; }

        internal CommitGroupStep Step(string name, string key, Task? hold = null, int starts = 1, CancellationToken token = default) =>
            new(key, starts, token, async () =>
            {
                lock (this) Alone.Add(name);
                Entered.TrySetResult();
                if (hold is not null) await hold;
                if (name == RefuseAlone) return null;
                return new Committed(true, Interlocked.Increment(ref _clock), []);
            }, members =>
            {
                lock (this) Merged.Add([.. members.Select(member => (string)member.Payload)]);
                if (MergeFailure is not null) throw MergeFailure;
                if (!MergeLands) return ValueTask.FromResult<IReadOnlyList<Committed>?>(null);
                return ValueTask.FromResult<IReadOnlyList<Committed>?>(
                    [.. members.Take(MergeShares ?? members.Count).Select(_ => new Committed(true, Interlocked.Increment(ref _clock), []))]);
            }, name);
    }

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException("commit group: " + what);
    }
}
