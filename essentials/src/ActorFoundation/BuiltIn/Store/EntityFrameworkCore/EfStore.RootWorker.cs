using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private WorkerRoots? _ordinaryRoots;
    private readonly object _workerBinding = new();
    private readonly object _creatorWitnessIssuer = new();

    // An Embedded owner serves generated roots in one partition, optionally restricted to an explicit set.
    internal sealed record WorkerRoot(string Tenant, string Reference, string Actor, int Partition, string Fingerprint)
    {
        internal bool Owns(InboxKey key) => key.Match is null && key.Scope switch
        {
            0 => key.Id == "root:" + Actor,
            -1 => SelfActor(key) == Actor || DeadlineActor(key) == Actor,
            InboxKey.FoundationOccurrenceScope => key.Id.StartsWith(Reference + "/", StringComparison.Ordinal) ||
                key.Id.StartsWith(PostgresRootAdmission.OperatorOccurrencePrefix + Reference + "/", StringComparison.Ordinal),
            > 0 => JobActor(key) == Actor,
            _ => false
        };
    }

    private sealed record PostgresCreatorWitness(object Issuer, WorkerRoot Root, Message Creator, long BirthTableOid, long Sequence)
        : RootCreatorWitness(Creator);

    internal sealed class WorkerRoots(int? partition, IReadOnlyList<WorkerRoot> roots, bool discover = false)
    {
        internal int? FixedPartition { get; } = partition;
        internal int Partition => FixedPartition ?? throw new InvalidOperationException("This node serves a runtime-owned set.");
        internal bool Includes(int home) => FixedPartition is null || FixedPartition == home;
        internal bool Discover { get; } = discover;
        internal bool RequiresCommittedTerminal { get; set; }
        internal bool RequiresDurableRetentionPolicy { get; set; }
        internal bool KeepsParkInputs { get; set; }
        internal bool KeepsParkArrivals { get; set; }
        internal bool KeepsPrivateParkInputs { get; set; }
        internal bool RecoversPark { get; set; }
        internal bool TakesLiveEventWaits { get; set; }
        internal bool SupportsMultipleTimedJobs { get; set; }
        internal bool SettlesParkedTimedJobs { get; set; }
        internal bool UsesWorkerAssignments { get; set; }
        internal Func<string, string, bool>? DeferredJobAdmission { get; set; }
        internal bool DefersJobBudget(Message creator) =>
            creator is { BindFoundationChild: true, Sender: not null, SenderCreation: > 0, TargetCreation: 1,
                Start: { Parent: null, Ephemeral: false, Creation: { Generation: 1, Previous: 0 } } start } &&
            DeferredJobAdmission?.Invoke(start.Model, start.Definition) == true;
        internal bool EndsCancelled { get; set; }
        internal bool KeepsEventWaits { get; set; }
        internal bool SupportsPublicEventRequests { get; set; }
        internal bool PagesPublicEvents { get; set; }
        internal bool PublishesAuthoredEvents { get; set; }
        internal bool MeasuresDueBacklog { get; set; }
        internal bool RefusesParkedOperators { get; set; }
        internal Func<StartSpec, object, bool>? ValidateInlineMaterial { get; set; }
        internal Func<string, Contract.ActorStatus, bool>? AllowsWriteFreeInlineCompletion { get; set; }
        internal object? InlineIssuer { get; set; }
        internal string? InlineHeldTenant { get; set; }
        internal bool RecoversInlineInitialRoots { get; set; }
        internal bool SettlesEndedMailbox { get; init; }
        internal Func<Contract.ActorHeader, bool>? AuthoredWithholds { get; init; }
        internal string[] Actors { get; } = roots.Select(r => r.Actor).ToArray();
        private readonly Dictionary<string, WorkerRoot> _actors = roots.ToDictionary(r => r.Actor, StringComparer.Ordinal);
        private readonly Dictionary<string, WorkerRoot> _references = roots.ToDictionary(r => r.Reference, StringComparer.Ordinal);
        internal WorkerRoot ForActor(string actor) => _actors.TryGetValue(actor, out var root) ? root : throw RootShape();
        internal WorkerRoot ForInput(InboxKey key)
        {
            var (name, creator) = InputBinding(key);
            var index = creator ? _actors : _references;
            return index.TryGetValue(name, out var root) && root.Owns(key) ? root : throw RootShape();
        }
    }

    internal sealed class RootHeaders(WorkerRoots roots, Func<string, CreationAddress, string>? childReference = null,
        Func<string, string>? childMessageHandle = null) : IRootDispatchHeaders
    {
        public (string Tenant, string Reference) Creator(Message creator)
        {
            if (roots.Discover)
            {
                if (creator.FoundationRootBinding is not { } binding || binding.Actor != creator.Target.Id || !roots.Includes(creator.Target.Partition) ||
                    creator.TargetCreation != 1 || creator.InboxKey != new InboxKey("root:" + binding.Actor))
                    throw new InvalidOperationException("The polled creator needs its admitted root identity.");
                return (binding.Tenant, binding.Reference);
            }
            var root = roots.ForActor(creator.Target.Id);
            return root.Owns(creator.InboxKey) ? (root.Tenant, root.Reference) : throw new InvalidOperationException("Unexpected root creator.");
        }

        public bool SupportsChildren => childReference is not null;
        public Func<string, string>? ChildMessageHandle => childMessageHandle;
        public string? ChildReference(string tenant, CreationAddress address) => childReference?.Invoke(tenant, address);

        public bool RequiresCommittedTerminal => roots.RequiresCommittedTerminal;
        public bool RequiresDurableRetentionPolicy => roots.RequiresDurableRetentionPolicy;
        public bool KeepsParkInputs => roots.KeepsParkInputs;
        public bool KeepsParkArrivals => roots.KeepsParkArrivals;
        public bool KeepsPrivateParkInputs => roots.KeepsPrivateParkInputs;
        public bool RecoversPark => roots.RecoversPark;
        public bool TakesLiveEventWaits => roots.TakesLiveEventWaits;
        public bool SupportsMultipleTimedJobs => roots.SupportsMultipleTimedJobs;
        public bool SettlesParkedTimedJobs => roots.SettlesParkedTimedJobs;
        public bool UsesWorkerAssignments => roots.UsesWorkerAssignments;
        public bool DefersJobBudget(Message creator) => roots.DefersJobBudget(creator);
        public bool EndsCancelled => roots.EndsCancelled;
        public bool KeepsEventWaits => roots.KeepsEventWaits;
        public bool SupportsPublicEventRequests => roots.SupportsPublicEventRequests;
        public bool PublishesAuthoredEvents => roots.PublishesAuthoredEvents;
        public bool RefusesParkedOperators => roots.RefusesParkedOperators;
        public bool SettlesEndedMailbox => roots.SettlesEndedMailbox;
        public Func<StartSpec, object, bool>? ValidateInlineMaterial => roots.ValidateInlineMaterial;
        public bool AllowsWriteFreeInlineCompletion(string tenant, Contract.ActorStatus status) =>
            roots.AllowsWriteFreeInlineCompletion?.Invoke(tenant, status) != false;
        public object? InlineIssuer => roots.InlineIssuer;
        public bool HoldsInlineCaller(string tenant) => roots.InlineHeldTenant == tenant;
        public bool RecoversInlineInitialRoots => roots.RecoversInlineInitialRoots;

        public FoundationDispatchHeader Checkpoint(InstanceRow row) =>
            throw new InvalidOperationException("PostgreSQL must load the root's public header with its checkpoint.");
    }

    private static (string Name, bool Creator) InputBinding(InboxKey key)
    {
        if (key.Match is null && key.Scope == 0 && key.Id.StartsWith("root:", StringComparison.Ordinal)) return (key.Id[5..], true);
        if (SelfActor(key) is { } self) return (self, true);
        if (DeadlineActor(key) is { } deadline) return (deadline, true);
        if (JobActor(key) is { } job) return (job, true);
        if (key.Match is null && key.Scope == InboxKey.FoundationOccurrenceScope)
        {
            var start = PostgresRootAdmission.IsOperatorOccurrence(key) ? PostgresRootAdmission.OperatorOccurrencePrefix.Length : 0;
            var split = key.Id.IndexOf('/', start);
            if (split > start) return (key.Id[start..split], false);
        }
        throw RootShape();
    }

    internal async Task<(WorkerRoots Scope, int Count)> BindWorkerPartitionAsync(int partition, CancellationToken token)
    {
        if (!postgres || Engine is not null || partition < 0 || await PartitionCountAsync(token) is not { } count || partition >= count)
            throw new InvalidOperationException("A generated-root owner requires an existing PostgreSQL partition.");
        // Like BindWorkerNode, refuse an unqualified writer before the owner marks its first inbox row.
        RequireQualifiedRootWriter();
        return (InstallWorkerScope(new(partition, [], discover: true)), count);
    }

    internal WorkerRoots BindWorkerNode(Func<Contract.ActorHeader, bool>? withholds = null)
    {
        if (!postgres || Engine is not null || !OwnedSetsAvailable)
            throw new NotSupportedException("A public root node requires PostgreSQL owned-set commits.");
        return InstallWorkerScope(new(null, [], discover: true) { AuthoredWithholds = withholds, SettlesEndedMailbox = withholds is not null });
    }

    internal RootHeaders WorkerHeaders(WorkerRoots roots) => new(roots, _rootChildReference, _rootChildMessageHandle);

    private bool AuthoredWithholding(WorkerRoot root, RootImage current) =>
        AuthoredWithholding(new(new(root.Reference), current.Model, root.Tenant, (Contract.ActorStatus)current.Status,
            current.Fault, null, current.TerminalAt, current.TypeData, current.Labels));

    private bool AuthoredWithholding(Contract.ActorHeader header) => _ordinaryRoots?.AuthoredWithholds?.Invoke(header) == true;

    private WorkerRoots InstallWorkerScope(WorkerRoots scope)
    {
        using var db = create();
        lock (_workerBinding)
        {
            if (_ordinaryRoots is not null)
                throw new InvalidOperationException("The PostgreSQL owner is already bound.");
            if (db.UsesRootJobProtocol != RootJobsEnabled || db.UsesRootTimedJobIssuance != RootTimedJobIssuanceEnabled ||
                db.UsesRootTimedJobSettlement != RootTimedJobSettlementEnabled || db.UsesRootTimedJobPreview != RootTimedJobPreviewEnabled ||
                db.UsesRootMultiTimedJobs != RootMultiTimedJobsEnabled)
                throw new StoreFormatException("The root owner must initialize its job capability before binding to the job profile.");
            if (RootTimedJobs && !RootTimedJobPreviewEnabled && (scope.Discover || scope.Actors.Length != 1))
                throw new NotSupportedException("The timed job fixture binds exactly one generated root.");
            if (db.UsesRootValueProtocol != RootValuesEnabled)
                throw new StoreFormatException("The PostgreSQL owner must initialize its value capability before binding to the value qualification profile.");
            scope.RequiresCommittedTerminal = db.UsesRootRetirement;
            scope.RequiresDurableRetentionPolicy = db.UsesRootRetentionPolicy;
            scope.KeepsParkInputs = db.UsesRootParkOpening;
            scope.KeepsParkArrivals = db.UsesRootParkArrivals;
            scope.KeepsPrivateParkInputs = db.UsesRootPrivateParkInputs;
            scope.RecoversPark = db.UsesRootParkRecovery;
            scope.RecoversInlineInitialRoots = db.UsesRootInlinePromotion;
            scope.TakesLiveEventWaits = db.UsesRootLiveEventWaits;
            scope.SupportsMultipleTimedJobs = db.UsesRootMultiTimedJobs;
            scope.SettlesParkedTimedJobs = db.UsesRootParkedTimedJobs;
            scope.UsesWorkerAssignments = db.UsesRootWorkerAssignments;
            scope.DeferredJobAdmission = db.UsesDeferredWorkerBudget ? SharesWorkerJobOrigin : null;
            scope.EndsCancelled = db.RootStateFamily.EndsCancelled;
            scope.KeepsEventWaits = db.UsesRootPublicEventStarts;
            scope.SupportsPublicEventRequests = db.UsesRootPublicEventStarts;
            scope.PagesPublicEvents = db.UsesRootPagedPublicEvents;
            scope.PublishesAuthoredEvents = db.UsesRootAuthoredEvents;
            if (scope.PublishesAuthoredEvents && RootSelfIssuer is null)
                throw new StoreFormatException("Authored event publication requires the bound root issuer.");
            scope.MeasuresDueBacklog = db.UsesRootDueBacklog;
            if (db.UsesRootChildren != (_rootChildReference is not null))
                throw new StoreFormatException("The root owner must initialize the child capability before binding.");
            scope.RefusesParkedOperators = db.UsesRootParkedOperators;
            if (_inlineStarts is { } inline && scope.Discover)
            {
                scope.ValidateInlineMaterial = inline.Validate;
                scope.AllowsWriteFreeInlineCompletion = inline.AllowsWriteFreeCompletion;
                scope.InlineIssuer = inline;
                scope.InlineHeldTenant = inline.HoldsAdditional ? inline.AdditionalScope!.Tenant : null;
            }
            Volatile.Write(ref _ordinaryRoots, scope);
            return scope;
        }
    }

    // Every lookup is bounded by the requested actor IDs and input keys. The host retains no index of the partition's birth history.
    private async Task<WorkerRoots> ResolveWorkerRootsAsync(WorkerRoots scope, IEnumerable<string> actors, IEnumerable<InboxKey> inputs,
        CancellationToken token, KernelDb? pinnedDb = null)
    {
        if (!scope.Discover) return scope;
        var actorIds = actors.ToHashSet(StringComparer.Ordinal);
        HashSet<string> references = new(StringComparer.Ordinal);
        foreach (var key in inputs)
        {
            var (name, creator) = InputBinding(key);
            (creator ? actorIds : references).Add(name);
        }
        if (actorIds.Count + references.Count == 0) return new(scope.FixedPartition, []);
        var ids = actorIds.ToArray();
        var refs = references.ToArray();
        if (pinnedDb is not null) return await ReadWorkerRootsAsync(pinnedDb, scope, ids, refs, token);
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        return await ReadWorkerRootsAsync(db, scope, ids, refs, token);
    }

    private static async Task<WorkerRoots> ReadWorkerRootsAsync(KernelDb db, WorkerRoots scope, string[] ids, string[] refs,
        CancellationToken token)
    {
        var found = await RootWorkerStatements.For(db).ReadRootsAsync(db, scope.FixedPartition, ids, refs, token);
        if (found.Any(root => !scope.Includes(root.Partition) || new InstanceRef(root.Actor).Partition != root.Partition)) throw RootShape();
        return new(scope.FixedPartition, found);
    }

    public bool CreationIdentityAvailable => _ordinaryRoots is not null;

    internal async Task<WorkerRoot> BindWorkerRootAsync(string tenant, string reference, CancellationToken cancellationToken = default)
    {
        var roots = await BindWorkerRootsAsync([(tenant, reference)], cancellationToken);
        return roots.ForActor(roots.Actors[0]);
    }

    internal async Task<WorkerRoots> BindWorkerRootsAsync(IReadOnlyList<(string Tenant, string Reference)> requested, CancellationToken cancellationToken)
    {
        if (!postgres || Engine is not null || _ordinaryRoots is not null || requested.Count == 0)
            throw new InvalidOperationException("Bind a new PostgreSQL client to generated roots in one partition.");
        var references = requested.Select(r => r.Reference).ToArray();
        var tenants = requested.Select(r => r.Tenant).ToArray();
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, cancellationToken);
        var bindings = await RootWorkerStatements.For(db).BindRootsAsync(db, tenants, references, cancellationToken);
        if (bindings.Count != requested.Count || !requested.ToHashSet().SetEquals(bindings.Select(r => (r.Tenant, r.Reference))) ||
            bindings.Any(r => r.Partition != bindings[0].Partition || new InstanceRef(r.Actor).Partition != r.Partition))
            throw new InvalidOperationException("The supplied roots must resolve exactly in their tenant and share one partition.");
        return InstallWorkerScope(new(bindings[0].Partition, bindings));
    }

    internal sealed record WorkerRootLoad(string Tenant, string Reference, string Actor, int Partition, string Fingerprint,
        string? Id, long Creation, string? State, byte[]? Wire, int? StateVersion, long? Revision, string? Header,
        History? History, InstanceStatus? Status, bool? Suspended, long? TerminalRevision, long? TerminalAt, long AsOf,
        string? Jobs, long? NextJobGeneration, string? Fault, long? ParkAt, string? Parent, string? Children);

    private IReadOnlyList<InstanceRow> MaterializeWorkerRoots(KernelDb db, WorkerRoots scope,
        IReadOnlyList<WorkerRootLoad> rows, int requestedCount)
    {
        if (rows.Count != requestedCount) throw RootShape();
        var result = new List<InstanceRow>(rows.Count);
        foreach (var row in rows)
        {
            if (!scope.Includes(row.Partition) || new InstanceRef(row.Actor).Partition != row.Partition) throw RootShape();
            if (row.Id is not { } id) continue;
            if (row is not { State: { } state, StateVersion: { } version, Revision: { } revision, Header: { } header,
                    History: { } history, Status: { } status, Suspended: { } suspended }) throw RootShape();
            var binding = new WorkerRoot(row.Tenant, row.Reference, row.Actor, row.Partition, row.Fingerprint);
            var physical = new PhysicalRoot(id, row.Creation, state, row.Wire, version, revision, header, history, status,
                suspended, row.TerminalRevision, row.TerminalAt, row.AsOf, row.Jobs, row.NextJobGeneration, row.Fault, row.ParkAt,
                row.Parent, row.Children);
            result.Add(WorkerRow(binding, DecodePhysicalRoot(db, physical)));
        }
        return result;
    }

    private InstanceRow WorkerRow(WorkerRoot root, RootImage image)
    {
        if (RootJobsEnabled)
        {
            var jobs = JobRegistry.Read(image.Jobs);
            // The initial staged SQLite worker persisted no generation on roots without jobs.
            var generation = !postgres && image.Jobs is null ? image.NextJobGeneration ?? 0 : image.NextJobGeneration;
            var parked = image is { Status: InstanceStatus.Faulted, ParkAt: > 0, TerminalAt: null, TerminalRevision: null };
            if (generation is not >= 0 || jobs.Count != 0 && image.Status != InstanceStatus.Running && !parked)
                throw RootShape();
            if (RootMultiTimedJobsEnabled)
            {
                var lastGeneration = -1L;
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var job in jobs)
                {
                    if (job.Generation <= lastGeneration || job.Generation >= generation.Value || !keys.Add(job.Key))
                        throw RootShape();
                    lastGeneration = job.Generation;
                }
            }
            else if (jobs.Count > 1 || jobs is [var job] && (job.Generation < 0 || job.Generation != generation - 1))
                throw RootShape();
        }
        else if (image.Jobs is not null || image.NextJobGeneration is > 0) throw RootShape();
        return new InstanceRow(image.Actor.Id, image.Model, image.Definition, image.Status, "null", image.Revision, image.Parent,
            Fault: image.Fault, History: image.History, Suspended: image.Suspended, StateVersion: image.StateVersion, Creation: image.Actor.Creation,
            StartIntent: root.Fingerprint, Jobs: image.Jobs, Children: image.Children,
            ParentCreation: image.Parent is not null ? 1 : 0).WithFoundationState(image.State)
            with
            {
                NextJobGeneration = image.NextJobGeneration ?? 0,
                FoundationDispatchHeader = new(root.Tenant, root.Reference, new(image.TypeData, image.Labels))
                {
                    Terminal = image.TerminalRevision is { } revision && image.TerminalAt is { } at ? new(revision, at) : null
                }
            };
    }

    private sealed record ScopedMarks(WorkerRoot Root, long Epoch, IReadOnlyList<InboxKey> Seen, IReadOnlyList<InboxKey> Trial,
        PostgresRootAdmission.PinnedMarkSource? PostgresSource) : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken cancellationToken)
        {
            return await Mark(Seen, false) && await Mark(Trial, true);

            async Task<bool> Mark(IReadOnlyList<InboxKey> keys, bool trial)
            {
                foreach (var group in keys.GroupBy(key => key.Scope switch
                         {
                             -1 when db.UsesRootTimedJobSettlement && DeadlineActor(key) is not null => RootTimedJobScope,
                             -1 => RootSelfScope,
                             > 0 => db.UsesRootTimedJobSettlement ? RootTimedJobScope : RootJobScope,
                             _ => key.Scope
                         }))
                {
                    var scope = group.Key;
                    var ids = group.Select(key => scope is RootJobScope or RootTimedJobScope ? StoredJobId(key) : key.Id).ToArray();
                    var count = await RootWorkerStatements.For(db).MarkAsync(db, Root, Epoch, trial, scope, ids, PostgresSource,
                        cancellationToken);
                    if (count != ids.Length) return false;
                }
                return true;
            }
        }
    }

    internal sealed record TerminalRootInputs(WorkerRoot Root, IReadOnlyList<InboxKey> Keys, FoundationSelfIssuer? Issue,
        Message? HeldOperator, string[] SettledJobs, Func<string, CreationAddress, string>? ChildReference,
        Func<string, string>? ChildHandle) : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken cancellationToken)
        {
            var terminal = await RootWorkerStatements.For(db).ReadTerminalAsync(db, Root, cancellationToken);
            if (terminal.Count != 1) return false;
            if (SettledJobs.Length > 0 && await db.Messages.AnyAsync(m => m.Target == Root.Actor && m.Partition == Root.Partition &&
                    m.InboxScope == RootTimedJobScope && SettledJobs.Contains(m.Id) && !m.Done, cancellationToken)) return false;
            if (db.UsesRootChildren)
                return await RootWorkerStatements.For(db).SettleEndedRootWithChildrenAsync(db, this, terminal[0], cancellationToken);
            return await SettleAsync(db, terminal[0], cancellationToken);
        }

        // The settle every engine shares. PostgreSQL also takes it for a root with children (RootWorkerStatements).
        internal async Task<bool> SettleAsync(KernelDb db, long terminalRevision, CancellationToken cancellationToken) =>
            (!db.UsesRootChildren || await CloseEndedChildRegistryAsync(db, Root, Keys, cancellationToken)) &&
                await SettleRootInputsAsync(db, Root.Reference, new(Root.Actor, 1), Keys,
                    HeldOperator is null ? null : [HeldOperator], Issue, false, cancellationToken) &&
                (!db.UsesRootChildren || await DrainRootChildCascadeAsync(db, Root, Keys, ChildReference, ChildHandle, terminalRevision, cancellationToken));
    }

    private sealed record PreparedRoot(TurnCommit? JournalTurn, QualifiedRootCheckpoint Checkpoint);

    private async ValueTask<Committed> CommitPreparedRootAsync(PartitionFence fence, TimeSpan lease, PreparedRoot prepared, CancellationToken token)
    {
        var sentAt = System.Diagnostics.Stopwatch.GetTimestamp();
        await using var db = create();
        await RequireStoreVersionsAsync(db, token);
        if (db.UsesRootJobProtocol)
            throw new NotSupportedException("The PostgreSQL job profile requires the qualified Worker checkpoint writer.");
        if (db.UsesRootValueProtocol)
            throw new NotSupportedException("The PostgreSQL value qualification requires the qualified Worker checkpoint writer.");
        if (db.UsesRootStableBody)
            throw new NotSupportedException("The PostgreSQL stable-body profile requires the qualified Worker checkpoint writer.");
        return await CommitAsync(new CommitBatch(fence.Partition, fence.Epoch, fence.Position, lease, false, [prepared.JournalTurn!], [], []),
            prepared.Checkpoint, sentAt, token);
    }

    private sealed record RootCheckpoints(IReadOnlyList<QualifiedRootCheckpoint> Commands, IReadOnlyDictionary<string, long> Revisions,
        bool JobProfile, bool TimedJobIssuance, bool TimedJobSettlement, bool TimedJobPreview, bool MultiTimedJobs, bool ValueProfile, IReadOnlySet<string> DeferredJournal,
        bool SqliteRuntime)
        : QualifiedRootCheckpoint(0)
    {
        internal IReadOnlyList<AuthoredRootPublication> Publications { get; init; } = [];
        internal override long RevisionFor(string actor) => Revisions[actor];

        internal RootCheckpoints BindRefusalSource(uint? marker) => Commands.Any(command => command is RefusedRootInput)
            ? this with
            {
                Commands = Commands.Select(command => command is RefusedRootInput refusal
                    ? refusal with { PostgresMarker = marker } : command).ToArray()
            }
            : this;
        internal override bool WritesJournal(string actor) => DeferredJournal.Contains(actor);
        internal override async ValueTask CheckBeforeWriteAsync(KernelDb db, CancellationToken cancellationToken)
        {
            foreach (var command in Commands) await command.CheckBeforeWriteAsync(db, cancellationToken);
        }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken cancellationToken)
        {
            if (db.UsesSqliteRootRuntime != SqliteRuntime) return false;
            if (db.UsesRootJobProtocol != JobProfile || db.UsesRootTimedJobIssuance != TimedJobIssuance ||
                db.UsesRootTimedJobSettlement != TimedJobSettlement || db.UsesRootTimedJobPreview != TimedJobPreview ||
                db.UsesRootMultiTimedJobs != MultiTimedJobs ||
                db.UsesRootValueProtocol != ValueProfile)
                return false;
            if (Commands.Count > 0 && Commands.All(command => command is InlineRootCheckpoint { SharedStart: not null }))
                return await RootCheckpointStatements.For(db).BindSharedInlineAsync(db, Commands.Cast<InlineRootCheckpoint>().ToArray(), cancellationToken);
            foreach (var command in Commands)
                if (!await command.BindCheckpointAsync(db, cancellationToken)) return false;
            return true;
        }
    }

    private static NotSupportedException RootShape() => new RootShapeRefusal();

    /// <summary>The writer's refusal of a turn it cannot persist without dropping effects.</summary>
    private sealed class RootShapeRefusal() : NotSupportedException("The PostgreSQL root owner cannot persist this batch without dropping effects.");

    private sealed record PostgresMarkPreparation(EfStore Store, WorkerRoots Scope, CommitBatch Batch) : QualifiedRootCheckpoint(0)
    {
        internal async Task<(RootCheckpoints Checkpoints, bool FenceChecked, long? FenceTime)> PrepareAsync(KernelDb db, CancellationToken token)
        {
            if (!db.UsesRootParkOpening || db.Database.CurrentTransaction is null)
                throw new StoreFormatException("The PostgreSQL mark plan requires the pinned owned transaction.");
            var inputs = Batch.Seen.Concat(Batch.Trial).Select(InputBinding).ToLookup(input => input.Creator, input => input.Name);
            var fences = Batch.Fenced;
            var checkFence = !Store.FenceInBatch && !Store.Unfenced && !Store.FenceIgnoresCount && !Store.UnorderedFenceLocks &&
                Batch.DueBacklog is null;
            var statements = RootAdmissionStatements.For(db);
            IReadOnlyList<WorkerRoot> matches;
            PostgresRootAdmission.PinnedMarkSource source;
            long? fenceTime;
            try
            {
                (matches, source, fenceTime) = await statements.PinMarkBindingsAsync(db, Scope.FixedPartition,
                    inputs[true].Distinct(StringComparer.Ordinal).ToArray(), inputs[false].Distinct(StringComparer.Ordinal).ToArray(),
                    checkFence ? fences : null, token);
            }
            catch (Exception error) when (statements.IsUnavailableSource(error))
            {
                throw new StoreFormatException("The qualified root store schema is unreadable.", error);
            }
            if (matches.Any(root => !Scope.Includes(root.Partition) || new InstanceRef(root.Actor).Partition != root.Partition)) throw RootShape();
            var roots = new WorkerRoots(Scope.FixedPartition, matches);
            var checkpoints = Store.WorkerCheckpoints(PrepareWorkerMarks(roots, Batch, fences.ToDictionary(fence => fence.Partition), source), [], []);
            return (checkpoints, checkFence, fenceTime);
        }

        internal override Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The PostgreSQL marks were not prepared.");
    }

    private async ValueTask<Committed> CommitWorkerRootAsync(WorkerRoots roots, CommitBatch batch, long sentAt, CancellationToken cancellationToken)
    {
        var fences = batch.Fenced;
        if (fences.Count == 0 || fences.Any(f => !roots.Includes(f.Partition)) ||
            fences[0] != new PartitionFence(batch.Partition, batch.Epoch, batch.Position) || batch.ClearJobTrials.Count != 0 ||
            batch.Window is not null || batch.PublicationReservation is not null ||
            batch.Turns.Select(t => t.Instance).Distinct().Count() != batch.Turns.Count) throw RootShape();

        if (batch.Seen.Concat(batch.Trial).Any(key =>
            key.Scope == -1 && (DeadlineActor(key) is not null ? !RootTimedJobSettlementEnabled : RootSelfIssuer is null) ||
            key.Scope > 0 && !RootJobsEnabled)) throw RootShape();
        StoreBatchRules.RequireDistinct(fences);
        if (postgres && OwnedCommit && roots.Discover && roots.KeepsParkInputs && batch.Turns.Count == 0 &&
            batch.Seen.Count + batch.Trial.Count > 0)
            return await CommitAsync(batch with { Seen = [], Trial = [] }, new PostgresMarkPreparation(this, roots, batch), sentAt, cancellationToken);

        // The queue spends each tenant's rate permit. Promotion reserves one node slot for the entire write batch.
        using var promotions = _inlineStarts is { } inline && batch.Turns.Any(turn => turn.RootCreator is InlineRootCreatorWitness)
            ? AdmissionPressure?.Begin(inline.Scope.Tenant, RootAdmissionKind.Start) : null;
        (CommitBatch Batch, RootCheckpoints Checkpoints, IReadOnlyDictionary<string, InlineRootResult>? InlineRefusals)? prepared;
        // Ordinary preparation only reads. When every turn that needs it is ordinary, those reads run in the commit's
        // own transaction: it is opened and pinned here, read from during preparation, and then written and committed.
        // The fence rows are locked by the first write, after the reads.
        KernelDb? scope = null;
        IDbContextTransaction? opened = null;
        // Disposing an open transaction rolls it back. A failure of this cleanup must not replace the failure that led
        // to it, and a broken connection has already ended the transaction.
        async ValueTask ReleaseAsync()
        {
            var (transaction, context) = (opened, scope);
            (opened, scope) = (null, null);
            try
            {
                if (transaction is not null) await transaction.DisposeAsync();
                if (context is not null) await context.DisposeAsync();
            }
            catch (Exception error) when (error is System.Data.Common.DbException or InvalidOperationException or IOException) { }
        }
        try
        {
            PinnedCommit? pinned = null;
            try
            {
                if (OwnedCommit && PreparesInCommit(roots, batch))
                {
                    scope = create();
                    if (scope.RequiresPinnedRootNamespace)
                    {
                        opened = await scope.Database.BeginTransactionAsync(cancellationToken);
                        // Starts of a shared commit write their history in steps of their own.
                        pinned = new(opened.GetDbTransaction(), await RootAdmissionStatements.For(scope).PinCommitNamespaceAsync(scope,
                            scope.UsesRootSequencedJournal && batch.Turns.Any(turn => turn.Journal is not null && !SharesCommit(turn)),
                            cancellationToken), ReleaseAsync);
                    }
                }
                prepared = await PrepareWorkerBatchAsync(roots, batch, promotions, sentAt, cancellationToken, pinned is null ? null : scope);
                if (prepared is { } pending && !await ProtectPreparedChildBirthsAsync(pending.Checkpoints, cancellationToken))
                    return new(false, 0, []);
            }
            catch (RootShapeRefusal refusal)
            {
                // The writer refused the batch before any of its rows was written (an inline start's prepared record is
                // reused when the start is offered again), and the fence held. The owner rereads, and parks a turn it
                // refuses again, as it parks a turn its dispatch refuses (#6923).
                await ReleaseAsync();
                if (!await HoldsAfterFailureAsync(batch, cancellationToken)) return new(false, 0, []);
                throw new StoreShapeRefusal(refusal.Message, refusal);
            }
            catch (Exception error) when (error is not (OperationCanceledException or NotSupportedException) &&
                Classify(error) is { Failure: Failure.Definite or Failure.Transient } failure)
            {
                // Preparation reads inputs before either transactional fence mode has run. The fence is read on another
                // connection, so this one is given back first.
                await ReleaseAsync();
                if (!await HoldsAfterFailureAsync(batch, cancellationToken)) return new(false, 0, []);
                if (ReferenceEquals(error, failure)) throw;
                throw failure;
            }
            if (prepared is not { } work) return new(false, 0, []);
            var shared = work.Checkpoints.Commands.OfType<InlineRootCheckpoint>().Where(command => command.SharedStart is not null).ToArray();
            if (shared.Length == 0)
            {
                var committed = await CommitAsync(work.Batch, work.Checkpoints, sentAt, cancellationToken, pinned);
                return committed.Landed && work.InlineRefusals is { Count: > 0 }
                    ? committed with { InlineRefusals = work.InlineRefusals } : committed;
            }
            return await CommitWithSharedStartsAsync(work.Batch, work.Checkpoints, shared, work.InlineRefusals,
                [.. batch.Turns.Select(turn => turn.Instance)], sentAt, cancellationToken, pinned);
        }
        finally
        {
            // Committed by the commit that joined it, or rolled back here.
            await ReleaseAsync();
        }
    }

    // A start that must commit with its first turn rides a shared commit when its turn ended or waits on one timer of
    // its own. That is decided per turn.
    private bool SharesCommit(TurnCommit turn) => _inlineStarts?.AtomicPrimary is not null && IsAtomicInline(turn) &&
        turn.RootCreator is InlineRootCreatorWitness { Creator.Start.RequiresInlineCommit: true };

    // Whether the batch's preparation is reads of births, prior checkpoints and inbox rows and nothing else: every turn is
    // an ordinary first turn or continuation, or a start of a shared commit, which reads nothing.
    private bool PreparesByReading(WorkerRoots roots, CommitBatch batch) =>
        postgres && roots.Discover && roots.KeepsParkInputs && RootsFromCreatorWitnesses(roots, batch) is null &&
        batch.Turns.Any(turn => !SharesCommit(turn)) &&
        batch.Turns.All(turn => SharesCommit(turn) || IsOrdinaryFirstTurn(turn) || IsOrdinaryContinuation(turn));

    // The same, and no turn starts a child. A child's birth is protected by a host callback between preparation and the
    // commit, and no Foundation transaction may be open across that callback.
    private bool PreparesInCommit(WorkerRoots roots, CommitBatch batch) =>
        PreparesByReading(roots, batch) && batch.Turns.All(turn => turn.FoundationRootChildSends is null or { Count: 0 });

    // How many starts one shared commit takes. A batch with more commits in several.
    private const int SharedCommitStarts = 16;

    // The batch commits in steps under the same fences. First everything that is not a shared start, in the ordinary
    // commit. Then the shared starts, up to SharedCommitStarts per transaction, whatever publications they start: the
    // Runtime protection locks the rows of each publication in that one transaction (#6350). A refused step of several
    // publications tries again with one step per publication. Each step moves the fences by its own journal rows, and the
    // next step starts there.
    // Until a step has landed, a failure is the batch's failure and the owner may offer the batch again. After that the
    // batch can no longer be offered again as a whole: a later step that fails leaves an unknown outcome, and the owner
    // recovers from the store. A shared step that is refused refuses its own starts and nothing else. Every step is
    // checked against the lease budget counted from when the batch was sent, so a step that comes too late refuses its
    // starts and does not commit past the lease.
    // A start that waits sends its timer, so a step of starts inserts messages too. The owner reads the insert
    // sequences of a batch in the order it submitted the turns ("submitted"), which is not the order of the steps.
    private async ValueTask<Committed> CommitWithSharedStartsAsync(CommitBatch batch, RootCheckpoints checkpoints,
        InlineRootCheckpoint[] shared, IReadOnlyDictionary<string, InlineRootResult>? prepared, string[] submitted,
        long sentAt, CancellationToken token, PinnedCommit? pinned = null)
    {
        var starts = shared.Select(command => command.Stage.Actor).ToHashSet(StringComparer.Ordinal);
        var sequences = batch.Turns.Any(turn => turn.Sent.Count > 0 && starts.Contains(turn.Instance))
            ? new Dictionary<string, ArraySegment<long>>(StringComparer.Ordinal) : null;
        var refusals = prepared is null ? new Dictionary<string, InlineRootResult>(StringComparer.Ordinal)
            : new Dictionary<string, InlineRootResult>(prepared, StringComparer.Ordinal);
        // Two attempts of one operation can reach one batch, for example a keyed Execute retried while its first attempt
        // runs. One receipt admits one of them. The others are refused here, without a reason, so durable admission
        // answers them from that receipt: in one statement the second receipt row would fail the whole batch.
        var operations = new HashSet<(string, string)>();
        var kept = new List<InlineRootCheckpoint>(shared.Length);
        foreach (var command in shared)
            if (operations.Add((command.Stage.Tenant, command.Stage.Operation))) kept.Add(command);
            else refusals[command.Stage.Actor] = new(InlineRootDisposition.Refused);
        if (kept.Count != shared.Length) shared = [.. kept];
        var current = batch;
        Committed? landed = null;

        var others = checkpoints.Commands.Where(command => command is not InlineRootCheckpoint { SharedStart: not null }).ToArray();
        var otherTurns = batch.Turns.Where(turn => !starts.Contains(turn.Instance)).ToArray();
        if (otherTurns.Length > 0 || others.Length > 0)
        {
            var step = current with { Turns = otherTurns };
            landed = await CommitAsync(step, checkpoints with { Commands = others }, sentAt, token, pinned);
            if (!landed.Landed) return landed;
            // The steps of starts use other connections. Give this one back before they begin.
            if (pinned is not null) await pinned.Release();
            Keep(step, landed);
            // The store wrote no journal row for a retention delete it refused, so the fence did not move for it.
            current = After(current, step.WithoutActorJournals(landed.RetentionRefusals));
        }

        var steps = new Stack<InlineRootCheckpoint[]>(shared.Chunk(SharedCommitStarts).Reverse());
        while (steps.TryPop(out var group))
        {
            var actors = group.Select(command => command.Stage.Actor).ToHashSet(StringComparer.Ordinal);
            // A refused step before this one did not use its positions. Each start takes its journal position from
            // where the fences stand now.
            var next = current.Fenced.ToDictionary(fence => fence.Partition, fence => fence.Position);
            var commands = group.Select(command => command with { Position = ++next[command.Stage.Partition] }).ToArray();
            var step = current with { Turns = [.. batch.Turns.Where(turn => actors.Contains(turn.Instance))] };
            Committed? result;
            try
            {
                result = await CommitSharedInlineAsync(step, checkpoints with { Commands = commands, Publications = [] }, sentAt, token);
            }
            catch (Exception error) when (landed is not null &&
                error is not (OperationCanceledException or StoreException { Failure: Failure.Unknown }))
            {
                // An earlier step landed, so the owner must not read this failure as "the batch did not happen".
                throw new StoreException(Failure.Unknown, "a step failed after an earlier step of its batch landed: " + error.Message, error);
            }
            var publications = group.GroupBy(command => (command.SharedStart!.Type, command.SharedStart.TypeData)).ToArray();
            if (result is null && publications.Length > 1)
            {
                // A step of several publications is refused as a whole when one of them no longer matches (retracted,
                // replaced). Each publication then tries again in a step of its own, so the refusal reaches only its
                // own starts. Nothing was written, so the fences have not moved.
                foreach (var publication in publications.Reverse()) steps.Push([.. publication]);
                continue;
            }
            if (result is null)
            {
                // Nothing of these starts exists and the fences have not moved. The cause can lie with the starts (the
                // publication no longer matches, an operation was admitted before, a start is too old) or with the
                // owner (fence or lease lost). No reason is given, because the answer does not say which. An owner
                // that lost its fence or lease has every later step refused the same way, and its next commit fails.
                foreach (var actor in actors) refusals[actor] = new(InlineRootDisposition.Refused);
                continue;
            }
            Keep(step, result);
            // A step of starts holds no retention delete, so it adds no retention refusals.
            landed = landed is null ? result : landed with { RetiredReplies = [.. landed.RetiredReplies, .. result.RetiredReplies] };
            current = After(current, step);
        }

        if (landed is null)
        {
            // Every shared step was refused and nothing else was in the batch. Commit the fences without the starts, as
            // for starts refused during preparation. That commit checks the fences itself: when it lands the owner is
            // sound and the starts are refused, otherwise the owner gives up its generation.
            landed = await CommitAsync(current with { Turns = [] },
                WorkerCheckpoints([], new(StringComparer.Ordinal), new(StringComparer.Ordinal)), sentAt, token);
            if (!landed.Landed) return landed;
        }
        if (sequences is not null)
            // A refused start wrote nothing and the owner reads no sequences for it. A default segment cannot be enumerated.
            landed = landed with { Seqs = [.. submitted.SelectMany(actor =>
                sequences.TryGetValue(actor, out var written) ? written : ArraySegment<long>.Empty)] };
        return refusals.Count > 0 ? landed with { InlineRefusals = refusals } : landed;

        // One sequence per message a turn sent, in the order the step wrote its turns.
        void Keep(CommitBatch step, Committed result)
        {
            if (sequences is null) return;
            var all = result.Seqs as long[] ?? [.. result.Seqs];
            var at = 0;
            foreach (var turn in step.Turns)
            {
                if (at + turn.Sent.Count > all.Length) break;
                sequences[turn.Instance] = new(all, at, turn.Sent.Count);
                at += turn.Sent.Count;
            }
            if (at != all.Length || step.Turns.Sum(turn => turn.Sent.Count) != all.Length)
                throw new StoreException(Failure.Unknown, "a landed step returned other insert sequences than its turns sent");
        }

        // The batch as the next step sees it: fences moved by the journal rows of the step that landed, and what a
        // batch writes once (the due-depth estimate) already written.
        static CommitBatch After(CommitBatch batch, CommitBatch step)
        {
            if (batch.Fences is null)
                return batch with { Position = batch.Position + step.PositionsIn(batch.Partition), DueBacklog = null };
            var fences = batch.Fences.Select(fence => fence with { Position = fence.Position + step.PositionsIn(fence.Partition) }).ToArray();
            var lowest = fences.MinBy(fence => fence.Partition)!;
            return batch with { Fences = fences, Partition = lowest.Partition, Epoch = lowest.Epoch, Position = lowest.Position, DueBacklog = null };
        }
    }

    // Null when the commit was refused: the protector answered false, and by its contract nothing was committed then.
    private async ValueTask<Committed?> CommitSharedInlineAsync(CommitBatch batch, RootCheckpoints checkpoints,
        long sentAt, CancellationToken token)
    {
        if (!postgres || !OwnedCommit || _inlineStarts?.AtomicPrimary is not { } protect ||
            batch.Seen.Count != 0 || batch.Trial.Count != 0 || batch.Turns.Count != checkpoints.Commands.Count ||
            checkpoints.Commands.Any(command => command is not InlineRootCheckpoint { SharedStart: not null }) ||
            checkpoints.Publications.Count != 0)
            throw RootShape();
        StoreBatchRules.Validate(batch, deferUpdateAliases: true, deferInsertAliases: HasActorAliases, ownedSets: OwnedSetsAvailable,
            supportsJobTrialClear: SupportsJobTrialClear, supportsDueBacklog: SupportsDueBacklog);
        CreationProtocol.RejectUnsupported(batch, physicalRetirement: true);
        CommitClockFacts.RejectUnsupported(batch);
        // The local owners of one database share their first-turn commits (EfStore.SharedCommitGroup.cs).
        if (_inlineStarts.CommitGroup is { } group)
            return await CommitSharedInlineGroupedAsync(group, batch, checkpoints, sentAt, token);
        return await CommitSharedInlineAloneAsync(batch, checkpoints, sentAt, token);
    }

    private async ValueTask<Committed?> CommitSharedInlineAloneAsync(CommitBatch batch, RootCheckpoints checkpoints,
        long sentAt, CancellationToken token)
    {
        if (_inlineStarts?.AtomicPrimary is not { } protect) throw RootShape();
        var waits = Waits(batch);
        var starts = checkpoints.Commands.Cast<InlineRootCheckpoint>().ToArray();
        var offers = starts.Select(command => command.SharedStart!).ToArray();
        Committed staged = new(false, 0, []);
        try
        {
            var accepted = await protect(offers, async (transaction, ct) =>
            {
                staged = await CommitOwnedAsync(batch, waits, sentAt, checkpoints, ct, transaction);
                return staged.Landed;
            }, () => !PastCommitStep(sentAt, batch) && starts.All(start => start.LeaseRemaining?.Invoke() > TimeSpan.Zero), token);
            return accepted && staged.Landed ? staged : null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested &&
            offers.Skip(1).Any(offer => offer.Type != offers[0].Type || offer.TypeData != offers[0].TypeData))
        {
            // A step of several publications ran out of the protection's budget, which it observes only before COMMIT:
            // nothing landed. As refused, it tries again with one step per publication, so a slow publication delays
            // only its own starts.
            return null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw Classify(error);
        }
    }

    private async Task<(CommitBatch, RootCheckpoints, IReadOnlyDictionary<string, InlineRootResult>?)?> PrepareWorkerBatchAsync(
        WorkerRoots roots, CommitBatch batch, RootAdmissionPressure.Attempt? promotions, long sentAt, CancellationToken cancellationToken,
        KernelDb? commitScope = null)
    {
        var byPartition = batch.Fenced.ToDictionary(f => f.Partition);
        PartitionFence FenceFor(WorkerRoot root) =>
            byPartition.TryGetValue(root.Partition, out var fence) ? fence : throw RootShape();
        var observed = RootsFromCreatorWitnesses(roots, batch);
        // Ordinary preparation only reads. One pinned source serves the births, prior checkpoints and inbox rows of the
        // whole batch: the commit's own transaction when the caller opened it ("commitScope"), otherwise a read transaction
        // that ends with the preparation. The commit checks and locks what it writes either way.
        var sharePreparation = commitScope is null && observed is null && PreparesByReading(roots, batch);
        await using var reading = sharePreparation ? create() : null;
        await using var pinned = reading is not null ? await BeginPinnedRootOperationAsync(reading, cancellationToken) : null;
        var db = commitScope ?? reading;
        var shares = commitScope is not null || pinned is not null;
        roots = observed ?? await ResolveWorkerRootsAsync(roots, batch.Turns.Where(t => t.RootCreator is not InlineRootCreatorWitness)
            .Select(t => t.Instance), batch.Seen.Concat(batch.Trial), cancellationToken, db);
        var commands = PrepareWorkerMarks(roots, batch, byPartition);
        var turns = new List<TurnCommit>();
        var revisions = new Dictionary<string, long>(StringComparer.Ordinal);
        List<AuthoredRootPublication>? publications = null;
        var positions = batch.Fenced.ToDictionary(fence => fence.Partition, fence => fence.Position);
        var deferred = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, InlineRootResult>? inlineRefusals = null;
        // The shared commits follow the rest of the batch, so their turns are prepared last, ordered by publication.
        bool Shares(TurnCommit turn) => SharesCommit(turn);
        static (string, string) Publication(TurnCommit turn) =>
            turn.RootCreator is InlineRootCreatorWitness { Creator.Start: { } start } ? (start.Model, start.Definition) : default;
        var ordered = batch.Turns.Any(Shares)
            ? [.. batch.Turns.Where(turn => !Shares(turn)), .. batch.Turns.Where(Shares).GroupBy(Publication).SelectMany(group => group)]
            : batch.Turns;
        foreach (var submitted in ordered)
        {
            var creator = observed is not null ? (PostgresCreatorWitness)submitted.RootCreator! : null;
            var turn = submitted.RootCreator is null ? submitted : submitted with { RootCreator = null };
            if (submitted.RootCreator is InlineRootCreatorWitness inline)
            {
                if (submitted.FoundationRetainedResponse is not null) throw RootShape();
                if (_inlineStarts is not { } installed || !ReferenceEquals(installed, inline.Issuer) ||
                    inline.Creator.FoundationRootBinding is not { } identity || installed.ScopeFor(identity.Tenant) is not { } scope ||
                    identity.Actor != turn.Instance || !byPartition.TryGetValue(inline.Creator.Target.Partition, out var fence))
                    throw RootShape();
                try { promotions?.RequireInlinePromotion(fence.Partition); }
                catch (RootAdmissionRefused refusal)
                {
                    (inlineRefusals ??= new(StringComparer.Ordinal)).Add(turn.Instance,
                        new(InlineRootDisposition.Refused, RefusalReason: refusal.Admission.Reason));
                    continue;
                }
                TimeSpan Remaining()
                {
                    var worker = inline.LeaseRemaining();
                    var commit = batch.Lease - System.Diagnostics.Stopwatch.GetElapsedTime(sentAt);
                    return worker < commit ? worker : commit;
                }
                var promotion = await PrepareInlineCheckpointAsync(scope, inline.Creator, turn, fence,
                    installed.ReceiptWindow, installed.Protect, installed, inline, Remaining, cancellationToken, atomic: Shares(submitted));
                if (promotion is null)
                {
                    (inlineRefusals ??= new(StringComparer.Ordinal)).Add(turn.Instance, new(InlineRootDisposition.Refused));
                    continue;
                }
                var position = ++positions[fence.Partition];
                var initial = (InlineRootCheckpoint)promotion.Checkpoint;
                if (initial.Publications.Count != 0)
                    (publications ??= []).AddRange(initial.Publications);
                turns.Add(promotion.JournalTurn!);
                revisions.Add(turn.Instance, initial.JournalRevision);
                deferred.Add(turn.Instance);
                commands.Add(initial with { Position = position });
                continue;
            }
            var root = roots.ForActor(turn.Instance);
            if (turn.FoundationRootPublications is { } authored)
            {
                if (_ordinaryRoots?.PublishesAuthoredEvents != true || RootSelfIssuer is not { } issuer)
                    throw RootShape();
                RootEventWaits.CollectPublications(root, turn, authored, issuer, publications ??= []);
                turn = turn with { FoundationRootPublications = null };
            }
            var preparationScope = shares || IsOrdinaryFirstTurn(turn) ? db : null;
            var prepared = await PrepareWorkerTurnAsync(root, turn, FenceFor(root), cancellationToken, preparationScope, creator);
            if (prepared is null) return null;
            var checkpoint = prepared.Checkpoint;
            if (prepared.JournalTurn is { } journal)
            {
                if (_ordinaryRoots?.TakesLiveEventWaits == true &&
                    (turn.Unsubscribe || turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0))
                    journal = RootEventWaits.Lower(root, turn, journal, _ordinaryRoots.KeepsEventWaits);
                turns.Add(journal);
                revisions.Add(journal.Instance, checkpoint.JournalRevision);
                if (journal.Journal is not null)
                {
                    var position = ++positions[root.Partition];
                    if (checkpoint is RootRetirement retirement)
                    {
                        checkpoint = retirement with { Position = position };
                        deferred.Add(journal.Instance);
                    }
                }
            }
            commands.Add(checkpoint);
            if (turn.FoundationTerminalOutput is { } output)
                commands.Add(new RootTerminalOutputCheckpoint(root, checkpoint.JournalRevision, output));
            if (turn.FoundationAssignmentCaptures is { } assignments)
                commands.Add(new RootAssignmentCheckpoint(root, checkpoint.JournalRevision, assignments));
            if (turn.FoundationRetainedResponse is { } response)
                commands.Add(checkpoint is RootRetirement retired
                    ? new RetainedRootResponseCheckpoint(root, checked(retired.Current.Revision + 1), response, Retired: true)
                    : new RetainedRootResponseCheckpoint(root, checkpoint.JournalRevision, response));
        }
        return (batch with { Turns = turns, Seen = [], Trial = [] },
            WorkerCheckpoints(commands, revisions, deferred) with { Publications = publications ?? [] }, inlineRefusals);
    }

    private static bool IsOrdinaryFirstTurn(TurnCommit turn) =>
        turn is { Expected: null, Row: not null, FoundationRootOperator: null, OpensPark: false, Delete: false } &&
        turn.RootCreator is not InlineRootCreatorWitness && turn.FoundationKept is null or { Count: 0 };

    private static bool IsOrdinaryContinuation(TurnCommit turn) =>
        turn is { Expected: not null, Row: not null, RootCreator: null, FoundationRootOperator: null, OpensPark: false,
            Delete: false, FoundationCascade: null } && turn.FoundationKept is null or { Count: 0 };

    private WorkerRoots? RootsFromCreatorWitnesses(WorkerRoots scope, CommitBatch batch)
    {
        if (!postgres || !scope.Discover || !scope.KeepsParkInputs || batch.Turns.Count == 0 ||
            batch.Seen.Count != 0 || batch.Trial.Count != 0) return null;
        var found = new List<WorkerRoot>(batch.Turns.Count);
        foreach (var turn in batch.Turns)
        {
            if (!IsOrdinaryFirstTurn(turn) || turn.RootCreator is not PostgresCreatorWitness witness ||
                !ReferenceEquals(_creatorWitnessIssuer, witness.Issuer) || witness.Root.Actor != turn.Instance || !scope.Includes(witness.Root.Partition) ||
                turn.Consumed is not [var creator] || creator != witness.Creator.InboxKey) return null;
            found.Add(witness.Root);
        }
        return new(scope.FixedPartition, found);
    }

    private static List<QualifiedRootCheckpoint> PrepareWorkerMarks(WorkerRoots roots, CommitBatch batch,
        IReadOnlyDictionary<int, PartitionFence> byPartition, PostgresRootAdmission.PinnedMarkSource? postgresSource = null)
    {
        var seen = batch.Seen.ToLookup(roots.ForInput);
        var trials = batch.Trial.ToLookup(roots.ForInput);
        var commands = new List<QualifiedRootCheckpoint>();
        foreach (var root in seen.Select(g => g.Key).Union(trials.Select(g => g.Key)))
        {
            if (!byPartition.TryGetValue(root.Partition, out var fence)) throw RootShape();
            commands.Add(new ScopedMarks(root, fence.Epoch, seen[root].ToArray(), trials[root].ToArray(), postgresSource));
        }
        return commands;
    }

    private RootCheckpoints WorkerCheckpoints(IReadOnlyList<QualifiedRootCheckpoint> commands, Dictionary<string, long> revisions,
        HashSet<string> deferred) => new(commands, revisions, RootJobsEnabled, RootTimedJobIssuanceEnabled, RootTimedJobSettlementEnabled,
            RootTimedJobPreviewEnabled, RootMultiTimedJobsEnabled, RootValuesEnabled, deferred, SqliteRuntime: !postgres);

    private static bool InputsMatch(WorkerRoot root, TurnCommit turn, bool jobs = false) =>
        turn.Done.All(k => k.Scope == InboxKey.FoundationOccurrenceScope && root.Owns(k)) &&
        turn.Consumed.All(k => (k.Scope == -1 || jobs && k.Scope > 0 ||
            IsChildOccurrence(root, k)) && root.Owns(k));

    private static bool IsRootJobInput(InboxKey key) => key.Scope > 0 || DeadlineActor(key) is not null;

    private static bool SameInputs(IEnumerable<Message> inputs, IEnumerable<InboxKey> expected)
    {
        var keys = inputs.Select(m => m.InboxKey).ToArray();
        return keys.Length == expected.Count() &&
            keys.GroupBy(k => k.Scope).All(group => group.SequenceEqual(expected.Where(key => key.Scope == group.Key)));
    }

    private async Task<PreparedRoot?> PrepareWorkerTurnAsync(WorkerRoot root, TurnCommit turn, PartitionFence fence,
        CancellationToken cancellationToken, KernelDb? pinnedScope = null, PostgresCreatorWitness? observedCreator = null)
    {
        if (turn.FoundationParkedJob is { } completion)
        {
            var parkedShape = new TurnCommit(root.Actor, null, null, turn.Consumed, turn.Done, turn.Sent,
                turn.Subscribed, turn.Unsubscribed, null, Held: turn.Held) { FoundationParkedJob = completion };
            if (_ordinaryRoots?.SettlesParkedTimedJobs != true || turn != parkedShape || turn.Held is { Count: > 0 } ||
                turn.Consumed.Count != 2 || turn.Done.Count != 0 || turn.Sent.Count != 0 || turn.Subscribed.Count != 0 ||
                turn.Unsubscribed.Count != 0 || !InputsMatch(root, turn, jobs: true))
                throw RootShape();
            return new(null, new ParkedTimedJobCheckpoint(root, completion, turn.Consumed));
        }
        if (turn.FoundationRootRefusedInput is { } refusal)
            return PrepareRootRefusal(root, turn, refusal);
        if (turn.FoundationRootTimerRearms is not null && turn.FoundationRootOperator?.Kind != Kinds.Recover)
            throw RootShape();
        if (turn.FoundationRetainedResponse is { } response &&
            (turn.Row is not { Parent: null } || turn.OpensPark || turn.FoundationRootOperator is { Kind: Kinds.Delete } ||
                turn.Delete && (response.Present || turn.FoundationRootOperator?.Operator?.RootThenDelete != true)))
            throw RootShape();
        if (turn.FoundationAssignmentCaptures is not null && (turn.Row is null || turn.Delete))
            throw RootShape();
        if (turn.FoundationTerminalOutput is not null &&
            (turn.Row?.Status != InstanceStatus.Finished || turn.Delete || turn.OpensPark || turn.FoundationRootOperator is not null))
            throw RootShape();
        if (!postgres && (turn.FoundationKept is not null && !turn.OpensPark && _ordinaryRoots?.KeepsParkArrivals != true ||
            turn.FoundationRootOperator is { Kind: not (Kinds.Terminate or Kinds.Delete) } sqliteOperator &&
            (sqliteOperator.Kind != Kinds.Recover || _ordinaryRoots?.RecoversPark != true)))
            throw new NotSupportedException("This SQLite root writer supports ordinary checkpoints, timed jobs, Park opening and selected Terminate and Delete.");
        if (turn is { Row.Status: InstanceStatus.Running, FoundationRootOperator: { Kind: Kinds.Terminate or Kinds.Delete,
                Operator: { RootParkMark: not null, RootParkClear: false } } stale })
            return await PrepareRecoveredParkRefusalAsync(root, turn, stale, cancellationToken);
        if (turn.FoundationRootOperator is { Kind: Kinds.Recover }) return await PrepareRootParkRecoverAsync(root, turn, cancellationToken);
        // A delete, or a retired marker, of an ended Faulted root goes on to retirement below.
        if (turn is { FoundationRootOperator: not null, Row: { Status: InstanceStatus.Faulted or InstanceStatus.Cancelled, Retired: false },
                OpensPark: false, FoundationKept: null, Delete: false } &&
            (turn.Row.Status == InstanceStatus.Faulted || turn.FoundationRootOperator.Operator?.RootParkMark is not null))
        {
            await using var profile = create();
            // S5b-2: an Open ("clearing" entry) or a page (no entry) of a clearing, or the end of the Park, clears kept rows.
            // S5b-3b: so does the protected end of a Delete, which discards the Park and keeps the row Faulted.
            if (profile.UsesRootParkedOperators)
                return turn.Row.Status == InstanceStatus.Cancelled || turn.FoundationRootOperator.Operator?.RootParkFacts is not null &&
                    (turn.Journal is null || turn.Journal.StartsWith("""{"Outcome":"clearing",""", StringComparison.Ordinal) ||
                        turn.Journal.StartsWith("""{"Outcome":"protected","Disposition":"discarded",""", StringComparison.Ordinal))
                    ? await PrepareRootParkedTerminateAsync(root, turn, cancellationToken)
                    : await PrepareRootParkedRefusalAsync(root, turn, cancellationToken);
        }
        if (turn.OpensPark && turn.Expected is null &&
            (!postgres || _ordinaryRoots?.PublishesAuthoredEvents == true ||
                _rootChildReference is not null && turn.Row?.Parent is not null))
            return await PrepareRootCreatorParkAsync(root, turn, fence, cancellationToken);
        if (turn.OpensPark || turn.FoundationKept is { Count: > 0 })
        {
            await using var profile = create();
            if (profile.UsesRootParkArrivals || profile.UsesRootParkOpening && turn.OpensPark)
                return await PrepareRootParkOpeningAsync(root, turn, profile.UsesRootParkedOperators, cancellationToken);
        }
        if (turn.Delete) return await PrepareRootRetirementAsync(root, turn, cancellationToken);
        if (turn.Row is null)
        {
            var held = turn.FoundationRootOperator;
            if (held is not null && (held.Operator?.RootHeldReply != true || held.Target.Id != root.Actor ||
                held.TargetCreation != 1 || turn.Done is not [var key] || key != held.InboxKey || turn.Consumed.Count != 0))
                throw RootShape();
            var ended = new TurnCommit(root.Actor, null, null, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed,
                turn.Unsubscribed, null, Held: turn.Held) { FoundationRootOperator = held };
            if (turn != ended || turn.Done.Count + turn.Consumed.Count == 0 || turn.Sent.Count != 0 ||
                turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 } ||
                !InputsMatch(root, turn, jobs: RootTimedJobSettlementEnabled)) throw RootShape();
            if (turn.Done is [var refused] && turn.Consumed.Count == 0 && PostgresRootAdmission.IsOperatorOccurrence(refused) &&
                await PrepareLiveCompoundRefusalAsync(root, refused, held, cancellationToken) is { } liveRefusal)
                return new(null, liveRefusal);
            // A job that was running when its root ended (a Terminate or a Faulted end settled it) finishes where nothing waits
            // for it: its ticket and deadline rows left with the end, so the job's own input settles nothing.
            var settled = turn.Consumed.Where(IsRootJobInput).Select(StoredJobId).ToArray();
            return new(null, new TerminalRootInputs(root, [.. turn.Done, .. turn.Consumed.Where(key => !IsRootJobInput(key))], RootSelfIssuer,
                WithoutParkFacts(held), settled, _rootChildReference, _rootChildMessageHandle));
        }
        var row = turn.Row;
        if (turn.FoundationRootChildSends is not null && _rootChildReference is null) throw RootShape();
        var childEffects = PrepareRootChildEffects(root, row, turn.FoundationRootChildSends ?? [], fence);
        var recalls = turn.FoundationSelfRecalls;
        var values = turn.FoundationValues;
        if (values is not null && (!RootValuesEnabled || turn.Expected is null || turn.FoundationRootOperator is not null))
            throw RootShape();
        if (recalls is not null && (RootSelfIssuer is null || turn.Expected is null ||
            recalls.Any(key => SelfActor(key) != root.Actor) ||
            turn.Consumed.Any(recalls.Contains) || turn.Sent.Any(m => recalls.Contains(m.InboxKey)))) throw RootShape();
        // A family that ends Faulted roots (timed-job settlement) commits a Faulted end from any turn, the first included.
        var timedFault = RootTimedJobSettlementEnabled && row.Status == InstanceStatus.Faulted;
        // A child occurrence is a parent's input or a child's notice, and its key does not say which. The stored rows do
        // (#6923): a parent's input is the authority that ends its child Cancelled, as a Terminate does, and a child's
        // final notice closes that child's entry in the registry this root's own Cancelled end cascades over. A root with
        // no registered child has no child's notice to tell apart, so the extra read is only paid where one can be.
        Message[] childInputs = [];
        RootImage? current = null;
        var parentInput = false;
        if (row.Status == InstanceStatus.Cancelled && turn.FoundationRootOperator is null && _rootChildReference is not null &&
            turn.Expected is not null && turn.Consumed.Any(key => IsChildOccurrence(root, key)))
        {
            current = await ReadCurrentRootAsync();
            if (current?.Revision != turn.Expected) return null;
            if (current.Children is null) parentInput = turn.Consumed is [var only] && IsChildOccurrence(root, only);
            else if (await ReadConsumedChildInputsAsync(root, turn.Consumed, pinnedScope, cancellationToken) is { } stored)
                childInputs = stored;
            else return null;
        }
        var terminated = row.Status == InstanceStatus.Cancelled && (turn.FoundationRootOperator is { Kind: Kinds.Terminate } ||
            turn.Consumed.Count == 1 && (parentInput || childInputs is [{ FoundationRootChildInput: true }]));
        // A step's Cancel (#6739): the model ends its root Cancelled on an ordinary input, where its family ends Cancelled roots.
        var cancelled = !terminated && row.Status == InstanceStatus.Cancelled && turn.FoundationRootOperator is null &&
            _ordinaryRoots?.EndsCancelled == true;
        if (row.Id != root.Actor ||
            row.Creation != 1 || !RootJobsEnabled && row.NextJobGeneration is not (null or 0) || row.StartIntent != root.Fingerprint || row.Revision != checked((turn.Expected ?? 0) + 1) ||
            row.Status is not (InstanceStatus.Running or InstanceStatus.Finished) && !timedFault && !terminated && !cancelled ||
            row.FoundationDispatchHeader is not { } header || header.Tenant != root.Tenant || header.Reference != root.Reference ||
            turn.Unsubscribe != (row.Status == InstanceStatus.Finished || timedFault || terminated || cancelled) ||
            _ordinaryRoots?.TakesLiveEventWaits != true && (turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0) ||
            turn.Held is { Count: > 0 }) throw RootShape();

        // Record equality checks the full shape, including extension fields. Adding a new durable effect
        // fails closed here until the qualified SQL writer can represent it.
        var supported = new TurnCommit(turn.Instance, row, turn.Expected, turn.Consumed, turn.Done, turn.Sent,
            turn.Subscribed, turn.Unsubscribed, turn.Journal, turn.Unsubscribe, turn.Held)
        {
            FoundationHeader = turn.FoundationHeader, FoundationRootOperator = turn.FoundationRootOperator, FoundationSelfRecalls = recalls,
            FoundationCascade = turn.FoundationCascade is { Input: null } cascade &&
                (cascade.Entries.Children.IsEmpty
                    ? RootTimedJobSettlementEnabled &&
                        (terminated || (cancelled || timedFault || row.Status == InstanceStatus.Finished) && turn.FoundationRootOperator is null)
                    : _rootChildReference is not null && (terminated || cancelled))
                ? cascade : null,
            FoundationRootJobCompletion = RootJobsEnabled ? turn.FoundationRootJobCompletion : null,
            FoundationValues = values,
            FoundationRootChildSends = turn.FoundationRootChildSends,
            FoundationTerminalOutput = turn.FoundationTerminalOutput,
            FoundationAssignmentCaptures = turn.FoundationAssignmentCaptures,
            FoundationRetainedResponse = turn.FoundationRetainedResponse
        };
        var supportedRow = new InstanceRow(row.Id, row.Model, row.Definition, row.Status, row.State, row.Revision,
            _rootChildReference is null ? null : row.Parent,
            History: row.History, Suspended: row.Suspended, StateVersion: row.StateVersion, Creation: 1, StartIntent: root.Fingerprint,
            Jobs: RootJobsEnabled ? row.Jobs : null, Children: childEffects?.Children,
            ParentCreation: _rootChildReference is not null && row.Parent is not null ? 1 : 0)
            { NextJobGeneration = row.NextJobGeneration, FoundationNullState = row.FoundationNullState, FoundationDispatchHeader = header };
        if (turn != supported || row != supportedRow) throw RootShape();
        var change = turn.FoundationHeader;
        if (change is not null && (change.TypeData != header.Header.TypeData || change.Labels.Count != header.Header.Labels.Count ||
            change.Labels.Any(pair => !header.Header.Labels.TryGetValue(pair.Key, out var value) || pair.Value != value))) throw RootShape();

        if (RootTimedJobIssuanceEnabled && turn.Expected is not null ||
            RootTimedJobs && !RootTimedJobPreviewEnabled && turn.Expected is null && !RootJobTicket.StartsTimedPair(turn.Sent, root.Actor, row.Model)) throw RootShape();
        var jobState = RootJobsEnabled ? new RootJobState(row.Jobs, row.NextJobGeneration) : null;
        PreparedRoot WithSends(PreparedRoot prepared, Message[] sends)
        {
            if (sends.Length != 0) prepared = prepared with { JournalTurn = prepared.JournalTurn! with { Sent = sends } };
            return WithRootChildEffects(prepared, childEffects, row.Parent);
        }
        var state = row.FoundationNullState ? null : row.State;
        if (turn.Expected is null)
        {
            if (turn.Journal is null || turn.Consumed is not [var key] || key != new InboxKey("root:" + root.Actor) ||
                turn.Done.Count != 0 || row.Suspended || change is null ||
                row.Status is InstanceStatus.Finished or InstanceStatus.Faulted or InstanceStatus.Cancelled && (turn.Sent.Count != 0 || row.Jobs is not null)) throw RootShape();
            var creator = observedCreator?.Creator ?? (pinnedScope is not null
                ? await PostgresRootAdmission.ReadPendingCreatorAsync(pinnedScope, root.Tenant, root.Reference, cancellationToken)
                : await ReadWorkerPendingCreatorAsync(root.Tenant, root.Reference, cancellationToken));
            if (creator is null) return null;
            if (row.Model != creator.Start!.Model || row.Definition != creator.Start.Definition || row.History != creator.Start.History || row.Parent != creator.Start.Parent) throw RootShape();
            var first = PrepareFirstRoot(root.Tenant, root.Reference, creator, fence, state, row.StateVersion,
                change.TypeData, change.Labels, turn.Journal, jobState, row.Status, header.TerminalGrowth,
                creatorSource: observedCreator is null ? null : (observedCreator.BirthTableOid, observedCreator.Sequence));
            if (_ordinaryRoots?.DefersJobBudget(creator) == true && row.Status == InstanceStatus.Running &&
                turn.Sent is [{ HasIssuedTicket: true, JobGeneration: 0 } dormant] &&
                RootJobTicket.ReadDeferred(dormant, row.Id, row.Model) is { } ticket)
            {
                if (row.NextJobGeneration != 1 || !JobRegistry.Read(row.Jobs).SequenceEqual([new JobRegistration(ticket.Key, 0)]))
                    throw RootShape();
                return WithSends(first with { Checkpoint = ((FirstRootCheckpoint)first.Checkpoint) with { DeferredJob = dormant } }, []);
            }
            return WithSends(first, EncodeRootFirstSends(root, row, turn));
        }

        var wires = EncodeRootSends(root, row, turn.Sent);
        if (turn.Done.Count + turn.Consumed.Count == 0 || !InputsMatch(root, turn, RootJobsEnabled))
            throw RootShape();
        current ??= await ReadCurrentRootAsync();
        if (current?.Revision != turn.Expected || row.Parent != current.Parent) return null;
        // A Terminate, or a Faulted or Finished end, of a root with outstanding timed jobs settles them: its cascade names exactly the root's
        // jobs. The assignment qualification discharges them by page; older profiles settle every timed row here.
        IReadOnlyList<InboxKey> inputKeys = turn.Consumed;
        string[]? settledJobs = null;
        var jobCascade = supported.FoundationCascade is { Entries.Jobs.IsEmpty: false } jobs ? jobs : null;
        var pagesJobs = jobCascade is not null && _ordinaryRoots?.UsesWorkerAssignments == true;
        // The model's own Cancelled end cascades over the children its final notices have not closed, whether any remains.
        if (cancelled)
            childEffects = WithSettledChildCascade(root, row, current.Children, childInputs, supported.FoundationCascade, childEffects,
                _rootChildMessageHandle, pagesJobs);
        else if (supported.FoundationCascade is { Entries.Children.IsEmpty: false } childCascade)
            childEffects = WithPendingChildCascade(root, row, current, childCascade, childEffects, pagesJobs);
        // A terminal result can settle its own recorded input and abandon other registered jobs in one commit.
        var endsFromTimedResult = RootMultiTimedJobsEnabled && turn.Consumed is [var input] && IsRootJobInput(input);
        var settlesJobs = !endsFromTimedResult && jobCascade is not null;
        if (settlesJobs)
        {
            if (current.Jobs is null || !JobRegistry.Read(current.Jobs).SequenceEqual(jobCascade!.Entries.Jobs)) throw RootShape();
            if (!pagesJobs)
            {
                await using var jobsDb = create();
                settledJobs = [.. await jobsDb.Messages.AsNoTracking().Where(m => m.Target == root.Actor && m.Partition == root.Partition &&
                    m.InboxScope == RootTimedJobScope && !m.Done).Select(m => m.Id).ToListAsync(cancellationToken)];
                if (settledJobs.Length == 0) throw RootShape();
            }
        }
        if (pagesJobs)
            childEffects = WithPagedRootJobs(root, row, jobCascade!.Entries, childEffects);
        if (row.Model != current.Model || row.Definition != current.Definition || row.History != current.History ||
            change is null && (header.Header.TypeData != current.TypeData || header.Header.Labels.Count != current.Labels.Count ||
                current.Labels.Any(pair => !header.Header.Labels.TryGetValue(pair.Key, out var value) || pair.Value != value))) throw RootShape();
        if (!settlesJobs && RootTimedJobSettlementEnabled &&
            (!RootTimedJobPreviewEnabled || turn.Consumed.Any(IsRootJobInput)))
        {
            var timed = await PrepareRootTimedTurnAsync(root, turn, row, state, current, fence, wires, pinnedScope, cancellationToken);
            return timed is null ? null : WithRootChildEffects(timed, childEffects, row.Parent);
        }
        await using var owned = pinnedScope is null ? create() : null;
        var db = pinnedScope ?? owned!;
        await using var pinned = owned is null ? null : await BeginPinnedRootOperationAsync(owned, cancellationToken);
        var ids = turn.Done.Concat(inputKeys).Select(key => key.Scope > 0 ? StoredJobId(key) : key.Id).ToArray();
        var messages = RootSelfIssuer is not null ? RootWorkerStatements.For(db).TurnInputs(db) : db.Messages;
        var records = await messages.AsNoTracking().Where(m => m.Target == root.Actor && m.Partition == root.Partition &&
            (m.InboxScope == InboxKey.FoundationOccurrenceScope || m.InboxScope == RootSelfScope || RootJobsEnabled && !RootTimedJobPreviewEnabled && m.InboxScope == RootJobScope) && m.EventMatch == null && ids.Contains(m.Id) && !m.Done).OrderBy(m => m.Seq).ToListAsync(cancellationToken);
        var inputs = records.Select(record => DecodeRootInput(db, record, root.Reference, RootSelfIssuer, RootJobsEnabled)).ToArray();
        if (!SameInputs(inputs, turn.Done.Concat(inputKeys))) return null;
        if (turn.FoundationRootOperator is { } command)
        {
            if (inputs is not [var persisted] || persisted != command) return null;
            if (command.Kind == Kinds.Terminate)
            {
                if (!db.UsesRootTermination || !terminated || row.Suspended != current.Suspended ||
                    turn.Sent.Count != 0 || recalls is not null || (current.Jobs is not null) != settlesJobs || row.Jobs is not null ||
                    row.StateVersion != current.StateVersion || turn.Journal is null) throw RootShape();
                return WithRootChildEffects(PrepareRootTurn(root.Tenant, root.Reference, current, inputs, fence, row.Status, state,
                    row.StateVersion, header.Header.TypeData, header.Header.Labels, turn.Journal, operatorTermination: true,
                    jobState: settlesJobs ? new(null, current.NextJobGeneration) : null, settledJobs: settledJobs,
                    withheldInputs: AuthoredWithholding(root, current)), childEffects, row.Parent);
            }
            if (!db.UsesRootOperatorProtocol || row.Status != InstanceStatus.Running ||
                row.Suspended != (command.Kind == Kinds.Suspend) || row.StateVersion != current.StateVersion || state != current.State ||
                turn.Sent.Count != 0 || recalls is not null || turn.Journal is not null) throw RootShape();
            return PrepareRootTurn(root.Tenant, root.Reference, current, inputs, fence, row.Status, state,
                row.StateVersion, header.Header.TypeData, header.Header.Labels, null, operatorSuspension: row.Suspended,
                terminalGrowth: header.TerminalGrowth, withheldInputs: AuthoredWithholding(root, current));
        }
        if (row.Suspended != current.Suspended || inputs.Any(input => input.Operator is not null)) throw RootShape();
        if (settlesJobs)
        {
            // An ordinary terminal end can recall its timers in the commit that settles its jobs.
            var recallsAtFaultedEnd = timedFault && !turn.OpensPark && turn.FoundationKept is null &&
                !turn.Consumed.Any(IsRootJobInput);
            if (!(terminated || cancelled || timedFault || row.Status == InstanceStatus.Finished) || turn.Sent.Count != 0 ||
                recalls is not null && !cancelled && row.Status != InstanceStatus.Finished && !recallsAtFaultedEnd ||
                row.Jobs is not null || turn.FoundationRootJobCompletion is not null ||
                values is not null || inputs.Any(input => input.Kind == Kinds.Job)) throw RootShape();
            return WithRootChildEffects(PrepareRootTurn(root.Tenant, root.Reference, current, inputs, fence, row.Status, state,
                row.StateVersion, header.Header.TypeData, header.Header.Labels, turn.Journal, recalls?.Select(key => key.Id).ToArray(),
                jobState: new(null, current.NextJobGeneration), terminalGrowth: header.TerminalGrowth, settledJobs: settledJobs),
                childEffects, row.Parent);
        }
        if (RootTimedJobPreviewEnabled)
            RequireRootTimedIssuance(turn, row);
        if (RootJobsEnabled) ValidateRootJobChange(current, row, inputs, turn.Sent, turn.FoundationRootJobCompletion, RootTimedJobs);
        return WithSends(PrepareRootTurn(root.Tenant, root.Reference, current, inputs, fence, row.Status, state,
            row.StateVersion, header.Header.TypeData, header.Header.Labels, turn.Journal, recalls?.Select(key => key.Id).ToArray(),
            jobState: jobState, jobCompletion: turn.FoundationRootJobCompletion, values: values, terminalGrowth: header.TerminalGrowth), wires);

        Task<RootImage?> ReadCurrentRootAsync() => pinnedScope is null
            ? ReadFirstRootAsync(root.Tenant, root.Reference, cancellationToken)
            : ReadFirstRootImageAsync(pinnedScope, root.Tenant, root.Reference, cancellationToken);
    }
}
