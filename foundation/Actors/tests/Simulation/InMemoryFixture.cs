using Elsa.Actors.Testing.InMemory;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Simulation;

/// <summary>Runs a composed test against the same rows, requests and owner as the reference provider.</summary>
public sealed class InMemoryFixture
{
    private readonly InMemoryStore _store;
    public const int HeaderReserve = HeaderLimits.VariableHeaderReserve;

    public InMemoryFixture(int partitions, Func<long> clock, SimulationFlaw flaws = SimulationFlaw.None,
        TimeSpan? parkedRetentionWindow = null, TimeSpan? ingressDeduplicationWindow = null)
    {
        _store = new(partitions, clock, (Flaw)flaws)
        {
            ParkedRetentionWindow = parkedRetentionWindow,
            IngressDeduplicationWindow = ingressDeduplicationWindow ?? TimeSpan.FromMinutes(1)
        };
    }

    internal InMemoryStore Physical => _store;
    public IWorkerStore Store => _store;
    public ValueTask PublishAsync(EventRow message) => EventRouting.PublishAsync(_store, message);
    public bool AllMessagesDone => _store.Messages.Values.All(m => m.Done);
    public Dictionary<string, InstanceRow> Instances => _store.Instances;
    public IReadOnlySet<SubscriptionRow> Subscriptions => _store.Subscriptions;
    public IReadOnlyDictionary<(string Key, string Id), EventRow> FoundationEvents => _store.FoundationEvents;
    public IReadOnlyDictionary<(string Key, string Id), EventRow> EventRows => _store.EventRows;
    public int JournalCount => _store.Journal.Count;
    public long Position(int partition) => _store.Partitions[partition].Position;
    public Func<InstanceRow, bool>? Refuses { set => _store.Refuses = value; }
    public int MessageCount => _store.Messages.Count;
    public bool HasMessage(string target, string kind) =>
        _store.Messages.Values.Any(row => row.Message.Target.Id == target && row.Message.Kind == kind);
    public bool HasConsumedDelivery(string target, string kind) =>
        _store.Messages.Values.Any(row => row.Message.Target.Id == target && row.Message.Kind == kind && row.KeptBy == ParkKeepReason.Consumed);
    public bool HasDiscardDrain(string target) => _store.Instances[target].ParkDiscard is not null;
    public bool IsPending(InboxKey key) => _store.Messages.GetValueOrDefault(key) is { Done: false };
    public ValueTask<int> SweepAsync(CancellationToken token = default) => _store.SweepAsync(token);
    public bool Contains(InboxKey key) => _store.Messages.ContainsKey(key);
    public Message MessageAt(InboxKey key) => _store.Messages[key].Message;
    public int PartitionOf(string id) => _store.Messages.Values.Single(item => item.Message.Id == id).Message.Target.Partition;
    public long Epoch(int partition) => _store.Partitions[partition].Epoch;
    public string? Owner(int partition) => _store.Partitions[partition].Owner;
    public long LeaseUntil(string node) => _store.Nodes[node].LeaseUntil;
    public CreationAddress? FoundationTarget(string tenant, string? reference) => _store.FoundationTarget(tenant, reference);
    public string? FoundationReferenceOf(string tenant, string? id, long creation) => _store.FoundationReferenceOf(tenant, id, creation);
    public InstanceRow? Row(string tenant, string id) => _store.ReadFoundationActor(tenant, id).Actor?.Row;

    public ActorCore.IActorReads Reads(int pageSize) => new ActorList(_store, pageSize);
    public ActorCore.IIngress Ingress(RequestLog log, string node, Func<ActorCore.BoundScope, string, bool>? authorizeOperator = null,
        SimulatedOwner? inlineOwner = null) =>
        new InMemoryIngress(_store, log.Requests, node, authorizeOperator, inlineOwner?.Worker.InMemoryStarts);

    public IWorkerStore Observe(Action committed, Action<CommitBatch, bool>? observeCommit = null, Func<CommitBatch, ValueTask>? beforeCommit = null) =>
        new CountingStore(_store, committed, observeCommit, beforeCommit);

    public BoundActor Bind(ActorCore.IActorType actor, (RequestLog Requests, string Node)? local = null,
        ReadOnlySpan<ContributionRule> supported = default, ReadOnlySpan<InMemoryMapping> mappings = default) =>
        new(new ActorAdapter(_store, actor, local is { } peer ? (peer.Requests.Requests, peer.Node) : null,
            supported, mappings.ToArray().Select(mapping => mapping.Binding).ToArray()));
}

public sealed class BoundActor
{
    internal BoundActor(IActorType actor) => Actor = actor;

    public static BoundActor ForModels(params IExecutionModel[] models) => new(new WorkflowInstance(models));
    public static BoundActor WithSequence(IExecutionModel model) => ForModels(model, new Sequence());
    internal IActorType Actor { get; }
}
