using Kernel.Runtime;

namespace Kernel.Durable;

/// <summary>
/// The host's watchdog (ownership-and-fencing, "Liveness follows the Worker's passes"). It guards the owner-path store calls: commit, take,
/// poll, load and heartbeat. A call that has outlasted twice the lease is cancelled. The store then closes its connection, and the server
/// rolls the transaction back. For a call that has still not ended a third of a lease later, one of two things happens:
/// <list type="bullet">
/// <item>Its caller awaits it, but the driver does not return: Npgsql waits without a limit for the answer to its cancel request while the
/// server is silent. The watchdog leaves the call behind. The caller gets <see cref="Failure.Unknown"/>, as for any lost answer, so it drops
/// what it had in memory and must take its partitions again under a new epoch. A commit that still arrives then changes nothing, because it
/// carries the old epoch.</item>
/// <item>The call blocks the thread of its caller, which nothing can take back. The watchdog ends the process, through <c>endProcess</c>: in
/// the Embedded profile, where the host process is the application, that is the application's policy.</item>
/// </list>
/// The host wraps its store with <see cref="Watch"/> and runs <see cref="RunAsync(Action{Exception}, CancellationToken)"/> beside its loops.
/// </summary>
public sealed class Watchdog
{
    private readonly TimeSpan _lease;
    private readonly Action<string> _endProcess;
    private readonly Func<long> _monotonic;
    private readonly HashSet<Call> _calls = [];

    public Watchdog(TimeSpan lease, Action<string> endProcess, Func<long>? monotonic = null) =>
        (_lease, _endProcess, _monotonic) = (lease, endProcess, monotonic ?? (static () => Environment.TickCount64));

    /// <summary>The calls that the watchdog cancelled, those of them that it left behind, and the times it ended the process.</summary>
    public long Closed => Interlocked.Read(ref _closed);
    public long LeftBehind => Interlocked.Read(ref _leftBehind);
    public long Ended => Interlocked.Read(ref _ended);
    private long _closed, _leftBehind, _ended;

    /// <summary>The store as the host's Workers use it: its owner-path calls are watched; every other call goes through as it is.</summary>
    public IKernelStore Watch(IKernelStore store) => new WatchedStore(this, store);

    private sealed class Call(string what, long started)
    {
        public string What => what;
        public long Started => started;
        public long? ClosedAt;
        public bool Ended;
        public volatile bool Awaited;       // the caller has its thread back
        public readonly CancellationTokenSource Close = new();
        public readonly TaskCompletionSource Leave = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal async ValueTask<T> RunAsync<T>(string what, CancellationToken cancellationToken, Func<CancellationToken, ValueTask<T>> call)
    {
        var entry = new Call(what, _monotonic());
        lock (_calls) _calls.Add(entry);
        try
        {
            var running = RunAsync(entry, cancellationToken, call);
            entry.Awaited = true;
            if (await Task.WhenAny(running, entry.Leave.Task) == running) return await running;

            // Nobody waits for the call anymore, so nobody else looks at its error.
            _ = running.ContinueWith(static left => left.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw new StoreException(Failure.Unknown, $"The {what} call did not end when it was cancelled. It was left behind, so its outcome is unknown.");
        }
        finally
        {
            lock (_calls) _calls.Remove(entry);
        }
    }

    // Keeps the token alive until the call itself ends, which can be long after its caller has gone on.
    private static async Task<T> RunAsync<T>(Call entry, CancellationToken cancellationToken, Func<CancellationToken, ValueTask<T>> call)
    {
        using var close = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, entry.Close.Token);
        try { return await call(close.Token); }
        // The link is this watchdog's own: a cancellation of its caller reached the call through it, so it is reported on
        // the caller's token, and the caller can tell its own cancellation by token (RuntimeNode tells a kill so).
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested && error.CancellationToken != cancellationToken)
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
    }

    internal async ValueTask RunAsync(string what, CancellationToken cancellationToken, Func<CancellationToken, ValueTask> call) =>
        await RunAsync(what, cancellationToken, async token => { await call(token); return true; });

    /// <summary>
    /// One look at the calls in flight: cancels each that has outlasted twice the lease, and a third of a lease later leaves it behind or, when it
    /// blocks its caller, ends the process. Returns how many it cancelled in this look.
    /// </summary>
    public int Check()
    {
        var now = _monotonic();
        var (twice, grace) = ((long)(_lease.TotalMilliseconds * 2), (long)(_lease.TotalMilliseconds / 3));
        List<Call> closing = [], blocking = [];
        lock (_calls)
            foreach (var call in _calls)
                if (call.ClosedAt is null && now - call.Started >= twice)
                {
                    call.ClosedAt = now;
                    closing.Add(call);
                }
                else if (call.ClosedAt is { } at && now - at >= grace)
                {
                    if (!call.Awaited)
                    {
                        if (!call.Ended) blocking.Add(call);
                    }
                    else if (call.Leave.TrySetResult()) Interlocked.Increment(ref _leftBehind);
                }
        foreach (var call in closing)
        {
            Interlocked.Increment(ref _closed);
            // On a thread of its own: an abort that throws or blocks neither ends the watchdog nor holds back its next look, and the blocked
            // aborts of an outage don't use up the thread pool.
            _ = Task.Factory.StartNew(() => { try { call.Close.Cancel(); } catch (Exception) { /* the grace covers it */ } },
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        if (blocking.Count > 0)
        {
            _endProcess($"the {blocking[0].What} call has blocked its caller for more than twice the lease and could not be cancelled: the process ends");
            // A policy that throws did not end the process, so the next look asks it again.
            foreach (var call in blocking) call.Ended = true;
            Interlocked.Increment(ref _ended);
        }
        return closing.Count;
    }

    /// <summary>
    /// The watchdog's loop: a look every third of the lease, until the token ends it. An end-process policy that throws
    /// is reported at once, and the watchdog goes on guarding the other calls.
    /// </summary>
    public async Task RunAsync(Action<Exception> onError, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try { Check(); }
            catch (Exception error) { onError(error); }
            try { await Task.Delay(_lease / 3, cancellationToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}

/// <summary>
/// A store whose owner-path calls the <see cref="Watchdog"/> watches: commits, takes and retakes, polls, loads and both
/// heartbeats. Every member of <see cref="IKernelStore"/> is its own, so no default of the interface stands in for the
/// inner store's (a reflection check in the runtime conformance's <c>WatchdogChecks</c>, run by <c>semantic</c>, holds it to that).
/// </summary>
public sealed class WatchedStore(Watchdog watchdog, IKernelStore inner) : IKernelStore, IFoundationSchedulingStore, IDueBacklogStore, IOwnerPollLookups
{
    public Func<long>? FoundationClock => inner.FoundationClock;
    string? IFoundationSchedulingStore.FoundationScheduleTenant(CreationAddress address) =>
        (inner as IFoundationSchedulingStore)?.FoundationScheduleTenant(address);
    ParkDrainSample? IFoundationSchedulingStore.SampleParkDrains(string node, IReadOnlyList<PartitionFence> owned, Func<InboxKey, bool> handedOffHere) =>
        (inner as IFoundationSchedulingStore)?.SampleParkDrains(node, owned, handedOffHere);
    public bool SupportsCommitWindow => inner.SupportsCommitWindow;
    bool IKernelStore.SupportsCascadePages => inner.SupportsCascadePages;
    public bool SupportsJobTrialClear => inner.SupportsJobTrialClear;
    public bool CreationIdentityAvailable => inner.CreationIdentityAvailable;
    public bool PhysicalRetirementAvailable => inner.PhysicalRetirementAvailable;
    public bool HasActorAliases => inner.HasActorAliases;
    public bool CommitClockAvailable => inner.CommitClockAvailable;
    public bool OwnedSetsAvailable => inner.OwnedSetsAvailable;

    bool IDueBacklogStore.MeasuresDueBacklog => inner is IDueBacklogStore { MeasuresDueBacklog: true };
    ValueTask<int> IDueBacklogStore.ReadPublishedDueBacklogAsync(int partition, CancellationToken cancellationToken) =>
        watchdog.RunAsync("published backlog", cancellationToken, token => ((IDueBacklogStore)inner).ReadPublishedDueBacklogAsync(partition, token));
    ValueTask<int> IDueBacklogStore.CountDueBacklogAsync(int partition, int cap, CancellationToken cancellationToken) =>
        watchdog.RunAsync("backlog", cancellationToken, token => ((IDueBacklogStore)inner).CountDueBacklogAsync(partition, cap, token));
    ValueTask<IReadOnlyList<DueBacklogSample>> IDueBacklogStore.SampleDueBacklogAsync(IReadOnlyList<DueBacklogRead> reads, int cap,
        CancellationToken cancellationToken) =>
        watchdog.RunAsync("backlog sample", cancellationToken, token => ((IDueBacklogStore)inner).SampleDueBacklogAsync(reads, cap, token));

    // The owner path, watched.
    public ValueTask<Committed> CommitAsync(CommitBatch batch, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("commit", cancellationToken, token => inner.CommitAsync(batch, token));
    public ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("take", cancellationToken, token => inner.TakeAsync(partition, node, lease, token));
    public ValueTask<OwnedLease> TakeAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("take", cancellationToken, token => inner.TakeAsync(partitions, node, lease, token));
    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("take", cancellationToken, token => inner.RetakeAsync(partition, node, epoch, lease, token));
    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, bool countDeaths, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("take", cancellationToken, token => inner.RetakeAsync(partition, node, epoch, lease, countDeaths, token));
    public ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("poll", cancellationToken, token => inner.PollAsync(partition, epoch, horizon, limit, token));
    public ValueTask<Polled> PollAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("poll", cancellationToken, token => inner.PollAsync(owned, horizon, limit, token));
    bool IOwnerPollLookups.CanPollLookups => inner is IOwnerPollLookups { CanPollLookups: true };
    ValueTask<(Polled Poll, IReadOnlyList<ActorLookup>? Lookups)> IOwnerPollLookups.PollLookupsAsync(IReadOnlyCollection<PartitionFence> fences,
        TimeSpan horizon, int limit, Func<Polled, string[]> selectLookups, CancellationToken cancellationToken) =>
        watchdog.RunAsync("poll and load", cancellationToken,
            token => ((IOwnerPollLookups)inner).PollLookupsAsync(fences, horizon, limit, selectLookups, token));
    public ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("load", cancellationToken, token => inner.LoadAsync(ids, token));
    public ValueTask<IReadOnlyList<ActorLookup>> LoadActorsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("load", cancellationToken, token => inner.LoadActorsAsync(ids, token));
    public ValueTask<NodeBeat> NodeHeartbeatAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("heartbeat", cancellationToken, token => inner.NodeHeartbeatAsync(node, lease, window, token));
    public ValueTask<Cluster> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default) =>
        watchdog.RunAsync("heartbeat", cancellationToken, token => inner.HeartbeatAsync(node, window, token));

    // Everything else, as it is. Whether releases and a pass's event writes are owner-path calls is open (#4880, 7048452155).
    public ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default) => inner.ReleaseAsync(partition, epoch, cancellationToken);
    public ValueTask ReleaseAsync(IReadOnlyCollection<PartitionFence> owned, CancellationToken cancellationToken = default) => inner.ReleaseAsync(owned, cancellationToken);
    public ValueTask<int?> PartitionCountAsync(CancellationToken cancellationToken = default) => inner.PartitionCountAsync(cancellationToken);
    public ValueTask<bool> AddAsync(Message message, CancellationToken cancellationToken = default) => inner.AddAsync(message, cancellationToken);
    public ValueTask<EventAcceptance> AddEventAsync(EventDelivery delivery, CancellationToken cancellationToken = default) => inner.AddEventAsync(delivery, cancellationToken);
    public ValueTask PublishAsync(EventRow @event, CancellationToken cancellationToken = default) => inner.PublishAsync(@event, cancellationToken);
    public ValueTask<IReadOnlyList<SubscriptionRow>> FindSubscriptionsAsync(string key, CancellationToken cancellationToken = default) => inner.FindSubscriptionsAsync(key, cancellationToken);
    public ValueTask SubscribeAsync(SubscriptionRow subscription, CancellationToken cancellationToken = default) => inner.SubscribeAsync(subscription, cancellationToken);
    public ValueTask<IReadOnlyList<EventRow>> FindEventsAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default) => inner.FindEventsAsync(keys, cancellationToken);
    public ValueTask<IReadOnlyList<EventRoute>> PublishedMatchesAsync(EventRow published, CancellationToken cancellationToken = default) => inner.PublishedMatchesAsync(published, cancellationToken);
    public ValueTask<IReadOnlyList<EventRoute>> KeptMatchesAsync(IReadOnlyList<SubscriptionRow> waits, CancellationToken cancellationToken = default) => inner.KeptMatchesAsync(waits, cancellationToken);
    public ValueTask<IReadOnlyList<JournalRow>> ReadJournalAsync(int partition, long after, int take, CancellationToken cancellationToken = default) => inner.ReadJournalAsync(partition, after, take, cancellationToken);
    public ValueTask<Projection> ProjectedAsync(int partition, CancellationToken cancellationToken = default) => inner.ProjectedAsync(partition, cancellationToken);
    public ValueTask<bool> ProjectAsync(int partition, long from, long to, IReadOnlyList<JournalRow> rows, CancellationToken cancellationToken = default) => inner.ProjectAsync(partition, from, to, rows, cancellationToken);
    public ValueTask<IReadOnlyList<ViewRow>> ReadViewsAsync(IReadOnlyCollection<string> instances, CancellationToken cancellationToken = default) => inner.ReadViewsAsync(instances, cancellationToken);
    public ValueTask<IReadOnlyList<JournalRow>> ReadJournalOfAsync(int partition, string instance, long after, CancellationToken cancellationToken = default) => inner.ReadJournalOfAsync(partition, instance, after, cancellationToken);
    public ValueTask<int> SweepAsync(CancellationToken cancellationToken = default) => inner.SweepAsync(cancellationToken);
}
