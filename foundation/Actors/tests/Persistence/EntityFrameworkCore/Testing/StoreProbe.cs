using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Observes the physical owner store while the host supplies its own projections and contribution mappings.</summary>
public class StoreProbe(Func<ActorDb> create, JournalProjection projection, IReadOnlyList<ContributionMapping> mappings)
{
    public static string OperationDigest(string id) => FoundationRootCreator.OperationDigest(id);
    public const long RootSelfScope = EfStore.RootSelfScope;
    public const long RootTimedJobScope = EfStore.RootTimedJobScope;
    public const string RootSelfWire = EfStore.RootSelfWire;
    public const int RootContentBytes = EfStore.RootContentBytes;

    public RootAdmissionPressure? AdmissionPressure { get; init; }
    public Func<string, string, bool>? SharesWorkerJobOrigin { get; init; }
    public ProtectChildBirthsAsync? ProtectChildBirths { get; init; }

    private readonly Lock _gate = new();
    private EfStore? _store;
    internal EfStore Physical
    {
        get
        {
            lock (_gate)
                return _store ??= new EfStore(create, projection)
                {
                    AdmissionPressure = AdmissionPressure,
                    SharesWorkerJobOrigin = SharesWorkerJobOrigin,
                    ProtectChildBirths = ProtectChildBirths
                };
        }
    }

    public IWorkerStore WorkerStore => Physical;
    public Task PrepareOwnerAsync(CancellationToken token) => Physical.PrepareOwnerAsync(token);
    public Task PrimeAdmissionPressureAsync(CancellationToken token) => Physical.PrimeAdmissionPressureAsync(token);

    public ValueTask<NodeBeat> NodeHeartbeatAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken cancellationToken = default) =>
        Physical.NodeHeartbeatAsync(node, lease, window, cancellationToken);
    public ValueTask<OwnedLease> TakeAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease, CancellationToken cancellationToken = default) =>
        Physical.TakeAsync(partitions, node, lease, cancellationToken);
    public ValueTask ReleaseAsync(IReadOnlyCollection<PartitionFence> owned, CancellationToken cancellationToken = default) =>
        Physical.ReleaseAsync(owned, cancellationToken);
    public ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        Physical.PollAsync(partition, epoch, horizon, limit, cancellationToken);
    public ValueTask<Polled> PollAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        Physical.PollAsync(owned, horizon, limit, cancellationToken);
    public ValueTask<int?> PartitionCountAsync(CancellationToken cancellationToken = default) =>
        Physical.PartitionCountAsync(cancellationToken);
    public ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default) =>
        Physical.TakeAsync(partition, node, lease, cancellationToken);
    public ValueTask<ClusterView> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default) =>
        Physical.HeartbeatAsync(node, window, cancellationToken);
    public ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default) =>
        Physical.ReleaseAsync(partition, epoch, cancellationToken);
    public ValueTask<Committed> CommitAsync(CommitBatch batch, CancellationToken cancellationToken = default) =>
        Physical.CommitAsync(batch, cancellationToken);
    public ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default) =>
        Physical.LoadAsync(ids, cancellationToken);
    public ValueTask<IReadOnlyList<JournalRow>> ReadJournalAsync(int partition, long after, int take, CancellationToken cancellationToken = default) =>
        Physical.ReadJournalAsync(partition, after, take, cancellationToken);
    public ValueTask<int> SweepAsync(CancellationToken cancellationToken = default) =>
        Physical.SweepAsync(cancellationToken);
    public ValueTask<long> ReadRootTimedJobPublicationTimeAsync(CancellationToken token) =>
        Physical.ReadRootTimedJobPublicationTimeAsync(token);

    public string IssueSelf(string origin, long revision, int ordinal, long? due) =>
        FoundationSelfSend.Issue(Physical.RootSelfIssuer!.Handle, origin, revision, ordinal, due);

    public Message EncodeImmediate(string actor, long revision, int ordinal, string kind)
    {
        var key = IssueSelf(CreationAddress.Origin(actor, 1), revision, ordinal, null);
        return Physical.EncodeRootSelf(actor, revision, ordinal, FoundationSelfSend.Create(actor, 1, key, kind, null));
    }

    public sealed class Binding
    {
        internal Binding(EfStore.OwnerBinding owner) => Owner = owner;
        internal EfStore.OwnerBinding Owner { get; }
    }

    public Binding BindWorkerNode(Func<ActorCore.ActorHeader, bool>? withholds = null) =>
        new(Physical.BindWorkerNode(withholds));

    public Binding BindWorkerNode(ActorCore.IActorType actor, ActorCore.IActorType? auxiliary) =>
        new(Physical.BindOwner(ActorAdapter.RootWithholding(actor, auxiliary), ContributionMapping.Bind(actor, auxiliary, mappings)));

    public sealed class BoundOwner
    {
        internal BoundOwner(IActorType adapter) => Adapter = adapter;
        internal IActorType Adapter { get; }
        public BoundOwner ObserveGrowthOf(string reference, IDictionary<long, long> growth) =>
            new(new ObserveGrowth(Adapter, reference, growth));
    }

    private sealed class ObserveGrowth(IActorType actor, string reference, IDictionary<long, long> growth) : IActorType
    {
        bool IActorType.AcceptsFoundationOperator(InstanceRow? row, Message message) => actor.AcceptsFoundationOperator(row, message);
        public bool SelectsAlone(string? model, InstanceRow? row, Delivery delivery) => actor.SelectsAlone(model, row, delivery);
        public bool RevisitsHeld(string? model, InstanceRow row, Delivery delivery) => actor.RevisitsHeld(model, row, delivery);
        public bool Withholds(InstanceRow row, ITurnServices services) => actor.Withholds(row, services);
        public TurnOutcome? Command(TurnInput input) => Observe(actor.Command(input));
        public async ValueTask<TurnOutcome> TurnAsync(TurnInput input) => Observe(await actor.TurnAsync(input))!;
        public TurnOutcome Park(InstanceRow? row, string address, IReadOnlyList<Delivery> taken, StartSpec? spec, string error) =>
            actor.Park(row, address, taken, spec, error);
        public ValueTask<object?> ExecuteJobAsync(string model, IJob job, CancellationToken token) => actor.ExecuteJobAsync(model, job, token);

        private TurnOutcome? Observe(TurnOutcome? outcome)
        {
            if (outcome?.Row is { FoundationDispatchHeader: { } header } row && header.Reference == reference)
                growth[row.Revision] = header.TerminalGrowth;
            return outcome;
        }
    }

    public BoundOwner Adapter(Binding binding, ActorCore.IActorType actor, bool heldReplies = true, bool issueSelf = true,
        bool useChildHandles = true, bool contributions = true) =>
        new(new ActorAdapter(useChildHandles ? Physical.WorkerHeaders(binding.Owner) : new EfStore.RootHeaders(binding.Owner),
            actor, issueSelf ? Physical.RootSelfIssuer : null, Physical.RootJobHandle,
            Physical.ReadRootTimedJobPublicationTimeAsync, rootHeldReplies: heldReplies, supported: contributions ? mappings.Select(m => m.Rule).ToArray() : []));

    public static long StableContentBytes(string family, string stored, string header, byte[]? wire, string? jobs, int reserve, long growth) =>
        EfStore.StableContentBytes(family, stored, header, wire, jobs, reserve, growth);

    public async Task<RootSnapshot?> ReadFirstRootAsync(string tenant, string reference, CancellationToken cancellationToken = default)
    {
        var row = await Physical.ReadFirstRootAsync(tenant, reference, cancellationToken);
        return row is null ? null : new RootSnapshot(row.Actor, row.Model, row.Definition, row.TypeData, row.Labels,
            row.State, row.StateVersion, row.Revision)
        {
            Parent = row.Parent, Children = row.Children, Fault = row.Fault, ParkAt = row.ParkAt, Jobs = row.Jobs,
            NextJobGeneration = row.NextJobGeneration, History = row.History, Status = row.Status, Suspended = row.Suspended,
            TerminalRevision = row.TerminalRevision, TerminalAt = row.TerminalAt
        };
    }

    public sealed record RootSnapshot(CreationAddress Actor, string Model, string Definition, string TypeData,
        IReadOnlyDictionary<string, string> Labels, string? State, int StateVersion, long Revision)
    {
        public string? Parent { get; init; }
        public string? Children { get; init; }
        public string? Fault { get; init; }
        public long? ParkAt { get; init; }
        public string? Jobs { get; init; }
        public long? NextJobGeneration { get; init; }
        public History History { get; init; }
        public InstanceStatus Status { get; init; }
        public bool Suspended { get; init; }
        public long? TerminalRevision { get; init; }
        public long? TerminalAt { get; init; }
    }

    /// <summary>The turn that applies an admitted creator, as the worker of an owner bound to its partition would save it.</summary>
    public static TurnCommit Birth(string tenant, string reference, Message creator, string state, string entries,
        InstanceStatus status = InstanceStatus.Running)
    {
        var start = creator.Start!;
        var header = new FoundationHeaderChange("", new Dictionary<string, string>());
        var row = new InstanceRow(creator.Target.Id, start.Model, start.Definition, status, "null", 1, null, History: start.History,
            Creation: 1, StartIntent: CreationProtocol.Fingerprint(start, creator.Kind, creator.Payload)).WithFoundationState(state) with
        {
            FoundationDispatchHeader = new(tenant, reference, header),
            NextJobGeneration = 0
        };
        return new(row.Id, row, null, [creator.InboxKey], [], [], [], [], entries, Unsubscribe: status != InstanceStatus.Running)
            { Header = header, Command = new StartActor() };
    }

    /// <summary>A message a turn sends to its own actor, remembered as issued by that turn the way the runner does.</summary>
    public Message SelfSend(string actor, long revision, int ordinal, string kind, string? payload, long? due = null)
    {
        var id = FoundationSelfSend.Issue(Physical.RootSelfIssuer!.Handle, CreationAddress.Origin(actor, 1), revision, ordinal, due);
        var message = FoundationSelfSend.Create(actor, 1, id, kind, payload, due);
        FoundationSelfSend.RememberIssuance(message, revision, ordinal);
        return message;
    }
}
