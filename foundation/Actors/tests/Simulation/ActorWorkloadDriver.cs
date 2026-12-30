using Elsa.Actors.Testing.InMemory;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Simulation;

/// <summary>Drives the in-memory actor runtime with the contribution bindings supplied by its test host.</summary>
public abstract class ActorWorkloadDriver : IAsyncDisposable
{
    private const long Initial = 1_702_000_000_000;
    private const long Lease = 50;
    private readonly InMemoryStore _store;
    private readonly IWorkerStore _wire;
    private readonly WorkerOptions _options;
    private readonly ContributionRule[] _rules;
    private readonly InMemoryContributionMapping[] _mappings;
    private readonly bool _mixedTypes;
    private readonly IReadOnlyList<ActorCore.IActorType> _alsoTypes;
    private sealed record Owner(DurableHost Host, List<IScopeActivation> Scopes);

    private readonly List<Owner> _owners = [];
    private ActorCore.IActorType _type;
    private readonly SortedDictionary<int, int> _placementOwners = [];
    private int _node;
    private bool? _loseAt;

    protected ActorWorkloadDriver(string model, int partitions, SimulationFlaw mutations, ActorCore.IActorType type,
        ReadOnlySpan<ContributionRule> rules, ReadOnlySpan<InMemoryMapping> mappings,
        int maxAttempts = 10, Func<ActorCore.BoundScope, string, bool>? authorizeOperator = null,
        Func<InstanceRow, bool>? refuses = null, Action<CommitBatch, bool>? observeCommit = null, int trialGroup = 1,
        bool mixedTypes = false, IReadOnlyList<ActorCore.IActorType>? alsoTypes = null)
    {
        var flaws = (Flaw)mutations;
        _rules = rules.ToArray();
        _mappings = mappings.ToArray().Select(mapping => mapping.Binding).ToArray();
        _alsoTypes = alsoTypes ?? [];
        ArgumentOutOfRangeException.ThrowIfLessThan(partitions, 2);
        _type = type;
        _mixedTypes = mixedTypes;
        var publication = 0;
        _store = new(partitions, () => Now, flaws)
        {
            Refuses = refuses,
            NewPublicationIncarnation = () => new Guid(++publication, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)
        };
        _wire = new CountingStore(_store, () => { }, (batch, landed) =>
        {
            observeCommit?.Invoke(batch, landed);
            ObserveCommit(batch, landed);
        });
        Ingress = new InMemoryIngress(_store, new Requests(model), model, authorizeOperator);
        Reads = new ActorList(_store, 7);
        _options = new()
        {
            Partitions = partitions, Lease = TimeSpan.FromMilliseconds(Lease), MaxAttempts = maxAttempts,
            TrialGroup = trialGroup,
            Monotonic = () => Now - Initial, WallClock = () => Now + 30, Flaws = flaws
        };
    }

    public ActorCore.IIngress Ingress { get; }
    public ActorCore.IActorReads Reads { get; }
    public long Now { get; private set; } = Initial;

    public void Advance(long milliseconds) => Now += milliseconds;

    /// <summary>Owns every virtual partition, for work whose placement the foundation chooses (a detached start).</summary>
    public async Task TakeAll()
    {
        for (var partition = 0; partition < _options.Partitions; partition++)
            if (_placementOwners.TryAdd(partition, 0)) await Take(partition, 0);
    }

    public async Task Start(IReadOnlyList<(ActorCore.BoundScope Scope, ActorCore.ActorRef Ref)> actors)
    {
        foreach (var partition in Placements(actors))
            if (_placementOwners.TryAdd(partition, 0)) await Take(partition, 0);
        Require(_placementOwners.Count > 1, "the fault driver must exercise multiple virtual partitions");
    }

    // Event admission cannot return a ref before the event-created actor starts. Only the host
    // uses these pending scopes to schedule the pass. The workload sees births through public reads.
    public async Task StartPendingEventCreators()
    {
        await MatchPendingEventWork();
        var pending = _store.Messages.Values.Where(row => !row.Done && row.Message.InboxScope == InboxKey.EventCreatorScope)
            .Select(row => row.Message.Target.Partition).Distinct().Order().ToArray();
        foreach (var partition in pending)
            if (_placementOwners.TryAdd(partition, 0)) await Take(partition, 0);
    }

    // Exercise independent parent and child owners. Co-located children stay where their parent already runs.
    public async Task<int> StartElsewhere(IReadOnlyList<(ActorCore.BoundScope Scope, ActorCore.ActorRef Ref)> actors)
    {
        var placements = Placements(actors);
        foreach (var partition in placements)
            if (_placementOwners.TryAdd(partition, 1)) await Take(partition, 1);
        return placements.Count(partition => _placementOwners[partition] == 1);
    }

    public bool OnSeparatePartitions(IReadOnlyList<(ActorCore.BoundScope Scope, ActorCore.ActorRef Ref)> actors) =>
        Placements(actors).Length == actors.Count;

    private int[] Placements(IReadOnlyList<(ActorCore.BoundScope Scope, ActorCore.ActorRef Ref)> actors) =>
        actors.Select(actor => _store.FoundationTarget(actor.Scope.Tenant, actor.Ref.Id) ??
                throw new InvalidOperationException("the issued ref has no committed scope binding"))
            .Select(address => new InstanceRef(address.Id).Partition)
            .Distinct().Order().ToArray();

    public Task TakeOver(ActorCore.IActorType type)
    {
        _type = type;
        return TakeOver();
    }

    public async Task TakeOver()
    {
        var old = _owners.SelectMany(owner => owner.Scopes).ToArray();
        _owners.Clear();
        Advance(Lease + 1);
        foreach (var (partition, owner) in _placementOwners) await Take(partition, owner);
        foreach (var owner in old)
        {
            await owner.WokenAsync(null);
            await owner.RunAsync();
            await owner.DisposeAsync();
        }
    }

    public Task LoseTurnCommit(bool landed) => LoseTurnCommit(landed, stopAfterLoss: false);

    public async Task LoseTurnCommit(bool landed, bool stopAfterLoss, bool allScopes = false)
    {
        _loseAt = landed;
        if (allScopes) await PassAll(6);
        else if (!stopAfterLoss) await Pass(6);
        else
        {
            for (var pass = 0; pass < 6 && _loseAt is not null; pass++) await Pass(1);
        }
        Require(_loseAt is null, "the scheduled commit loss was not reached");
    }

    private async Task StartPendingEventWork()
    {
        var placements = _store.Messages.Values.Where(row => !row.Done && IsEventWork(row.Message))
            .Select(row => row.Message.Target.Partition).Distinct().Order().ToArray();
        foreach (var partition in placements)
            if (_placementOwners.TryAdd(partition, 0)) await Take(partition, 0);
    }

    private static bool IsEventWork(Message message) =>
        message.FoundationPublish is not null || message.ParkCatchUp is { Starts: true };

    private async Task MatchPendingEventWork()
    {
        await StartPendingEventWork();
        // Stage the durable creator rows before arming the actor-turn fault. A publisher may
        // share its virtual partition with a creator, so a normal scope pass could run the birth.
        for (var pass = 0; pass < 4; pass++)
        foreach (var owner in _owners)
        {
            var worker = owner.Host.NodeWorker!;
            await worker.PollAsync();
            await worker.MeetAsync();
        }
        Require(_store.Messages.Values.All(row => row.Done || !IsEventWork(row.Message)),
            "the driver did not settle pending event work before the birth fault");
    }

    public async Task Pass(int count)
    {
        await StartPendingEventWork();
        // Renewal is a separate node heartbeat. A quiet scope can own a future timer without writing a turn.
        foreach (var owner in _owners)
            await owner.Host.HeartbeatAsync(TimeSpan.FromMilliseconds(2 * Lease));
        for (var pass = 0; pass < count; pass++)
        foreach (var owner in _owners.Where(owner => owner.Scopes.Count > 0))
        {
            await owner.Scopes[0].WokenAsync(null);
            await owner.Scopes[0].RunAsync();
        }
    }

    /// <summary>A pass over every owned scope, where <see cref="Pass"/> drives each owner's first: for work the foundation spreads.</summary>
    public async Task PassAll(int count)
    {
        await StartPendingEventWork();
        foreach (var owner in _owners)
            await owner.Host.HeartbeatAsync(TimeSpan.FromMilliseconds(2 * Lease));
        for (var pass = 0; pass < count; pass++)
        foreach (var scope in _owners.SelectMany(owner => owner.Scopes))
        {
            await scope.WokenAsync(null);
            await scope.RunAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var owner in _owners.SelectMany(owner => owner.Scopes)) await owner.DisposeAsync();
    }

    private async Task Take(int partition, int node)
    {
        while (_owners.Count <= node)
        {
            IActorType adapter = new ActorAdapter(_store, _type,
                supported: _rules, mappings: _mappings);
            if (_mixedTypes) adapter = new ActorTypeRouter(new WorkflowInstance([]), new Dictionary<string, IActorType> { [_type.Type] = adapter });
            else if (_alsoTypes.Count != 0)
                adapter = new ActorTypeRouter(adapter, _alsoTypes.ToDictionary(type => type.Type,
                    type => (IActorType)new ActorAdapter(_store, type,
                        supported: _rules, mappings: _mappings)));
            var host = DurableHost.ForNode($"contract-node-{++_node}", _wire, adapter, _options.Partitions, _options);
            _owners.Add(new(host, []));
        }

        var owner = _owners[node];
        var activation = await owner.Host.ActivateAsync(partition);
        Require(activation is not null, "the driver could not acquire the scope");
        owner.Scopes.Add(activation!);
    }

    private void ObserveCommit(CommitBatch batch, bool landed)
    {
        if (_loseAt != landed || batch.Positions == 0) return;
        _loseAt = null;
        throw new StoreException(Failure.Unknown, "simulated loss of the turn commit answer");
    }

    private static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}
