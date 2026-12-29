namespace Elsa.Workflows.Engine.Simulation;

// Delay a successful commit's response, after the inner store has actually committed.
internal sealed class DelayedCommit(IWorkerStore inner) : IWorkerStore
{
    internal static DelayedCommit CaseInsensitive(InMemoryStore store) => new(store)
    {
        AliasLookup = names => names.Select(name =>
        {
            var row = store.Instances.Values.SingleOrDefault(r => string.Equals(r.Id, name, StringComparison.OrdinalIgnoreCase));
            return new ActorLookup(name, row?.Id ?? names.First(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)), row);
        }).ToList()
    };

    public Func<long>? FoundationClock => inner.FoundationClock;
    public bool SupportsCascadePages => inner.SupportsCascadePages;
    public bool SupportsJobTrialClear => inner.SupportsJobTrialClear;
    public bool CreationIdentityAvailable => inner.CreationIdentityAvailable;
    public bool PhysicalRetirementAvailable => inner.PhysicalRetirementAvailable;
    public bool CommitClockAvailable => inner.CommitClockAvailable;
    public bool OwnedSetsAvailable => !WithoutOwnedSets && inner.OwnedSetsAvailable;   // the set operations go through this wrapper's own calls
    public bool DelayNext, DelayTake, LoseNext, WithoutOwnedSets, DelayRetake, FailRetake;
    public Action? OnAbort;
    public bool AbortOnToken;       // The delayed commit aborts on its token, as a store whose connection is closed does
    public TaskCompletionSource Retaken = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource RetakeReply = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<CommitBatch> Batches { get; } = [];
    public Func<CancellationToken, Task>? BeforePoll, AfterLoad;
    public Action<Polled>? BeforePollReply;
    public Action<CommitBatch>? BeforeCommit;
    public Func<Task>? HoldNext;    // the next commit reaches the store only after this, whatever its token does
    public Committed? Held;         // what the store then made of it
    public Func<Polled, Task>? HoldPollReply;
    public int PollCalls, LoadCalls, CommitCalls;
    public TaskCompletionSource Taken = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource TakeReply = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Landed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async ValueTask<Committed> CommitAsync(CommitBatch batch, CancellationToken cancellationToken = default)
    {
        CommitCalls++;
        Batches.Add(batch);
        BeforeCommit?.Invoke(batch);
        if (HoldNext is { } hold)
        {
            HoldNext = null;
            await hold();
            return Held = await inner.CommitAsync(batch, CancellationToken.None);
        }
        var result = await inner.CommitAsync(batch, cancellationToken);
        using var abort = OnAbort is { } onAbort ? cancellationToken.Register(onAbort) : default;      // A3: an abort that throws or blocks
        if (DelayNext) { DelayNext = false; Landed.TrySetResult(); await (AbortOnToken ? Reply.Task.WaitAsync(cancellationToken) : Reply.Task); }
        if (LoseNext) { LoseNext = false; throw new IOException("the commit executed and its answer was lost"); }
        return result;
    }
    public async ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken ct = default)
    {
        var result = await inner.TakeAsync(partition, node, lease, ct);
        await WaitForTakeReply();
        return result;
    }
    public async ValueTask<OwnedLease> TakeAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease, CancellationToken ct = default)
    {
        var result = await inner.TakeAsync(partitions, node, lease, ct);
        await WaitForTakeReply();
        return result;
    }
    private async Task WaitForTakeReply()
    {
        if (DelayTake) { DelayTake = false; Taken.TrySetResult(); await TakeReply.Task; }
    }
    public async ValueTask<OwnedLease> RetakeAsync(IReadOnlyCollection<PartitionFence> held, string node, TimeSpan lease, bool countDeaths, CancellationToken ct = default)
    {
        if (FailRetake) { Retaken.TrySetResult(); await RetakeReply.Task; throw new IOException("the retake never reached the store"); }
        var result = await inner.RetakeAsync(held, node, lease, countDeaths, ct);
        if (DelayRetake) { DelayRetake = false; Retaken.TrySetResult(); await RetakeReply.Task; }
        return result;
    }
    public Func<NodeBeat, Task<NodeBeat>>? HeartbeatReply;      // The answer as the wire delivers it (delayed or altered)
    public async ValueTask<NodeBeat> NodeHeartbeatAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken ct = default)
    {
        var answer = await inner.NodeHeartbeatAsync(node, lease, window, ct);
        return HeartbeatReply is { } reply ? await reply(answer) : answer;
    }
    public ValueTask<ClusterView> HeartbeatAsync(string node, TimeSpan window, CancellationToken ct = default) => inner.HeartbeatAsync(node, window, ct);
    public bool FailRelease;      // The next release fails before it reaches the store
    public ValueTask ReleaseAsync(int partition, long epoch, CancellationToken ct = default)
    {
        if (!FailRelease) return inner.ReleaseAsync(partition, epoch, ct);
        FailRelease = false;
        throw new IOException("the release never reached the store");
    }
    public async ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken ct = default)
    {
        PollCalls++;
        if (BeforePoll is not null) await BeforePoll(ct);
        var response = await inner.PollAsync(partition, epoch, horizon, limit, ct);
        BeforePollReply?.Invoke(response);
        if (HoldPollReply is not null) await HoldPollReply(response);
        return response;
    }
    public ValueTask<bool> AddAsync(Message message, CancellationToken ct = default) => inner.AddAsync(message, ct);
    public ValueTask<EventAcceptance> AddEventAsync(EventDelivery delivery, CancellationToken ct = default) => inner.AddEventAsync(delivery, ct);
    public ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken ct = default) => inner.LoadAsync(ids, ct);
    public Func<IReadOnlyCollection<string>, IReadOnlyList<ActorLookup>>? AliasLookup;
    public bool HasActorAliases => AliasLookup is not null || inner.HasActorAliases;
    public async ValueTask<IReadOnlyList<ActorLookup>> LoadActorsAsync(IReadOnlyCollection<string> ids, CancellationToken ct = default)
    {
        LoadCalls++;
        var rows = AliasLookup?.Invoke(ids) ?? await inner.LoadActorsAsync(ids, ct);
        if (AfterLoad is not null) await AfterLoad(ct);
        return rows;
    }
    public ValueTask PublishAsync(EventRow row, CancellationToken ct = default) => inner.PublishAsync(row, ct);
    public ValueTask SubscribeAsync(SubscriptionRow row, CancellationToken ct = default) => inner.SubscribeAsync(row, ct);
    public ValueTask<IReadOnlyList<SubscriptionRow>> FindSubscriptionsAsync(string key, CancellationToken ct = default) => inner.FindSubscriptionsAsync(key, ct);
    public ValueTask<IReadOnlyList<EventRow>> FindEventsAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default) => inner.FindEventsAsync(keys, ct);
    public ValueTask<IReadOnlyList<EventRoute>> PublishedMatchesAsync(EventRow published, CancellationToken ct = default) => inner.PublishedMatchesAsync(published, ct);
    public ValueTask<IReadOnlyList<EventRoute>> KeptMatchesAsync(IReadOnlyList<SubscriptionRow> waits, CancellationToken ct = default) => inner.KeptMatchesAsync(waits, ct);
    public ValueTask<IReadOnlyList<JournalRow>> ReadJournalAsync(int partition, long after, int take, CancellationToken ct = default) => inner.ReadJournalAsync(partition, after, take, ct);
    public ValueTask<int> SweepAsync(CancellationToken ct = default) => inner.SweepAsync(ct);
}
