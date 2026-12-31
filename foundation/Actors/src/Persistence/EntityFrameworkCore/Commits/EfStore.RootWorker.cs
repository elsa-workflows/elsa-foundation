using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    private OwnerBinding? _owner;
    private readonly object _workerBinding = new();

    /// <summary>A workflow that an owner serves: its tenant, its public reference and the row and partition of its actor.</summary>
    internal sealed record WorkerRoot(string Tenant, string Reference, string Actor, int Partition, string Fingerprint)
    {
        internal bool Owns(InboxKey key) => key.Match is null && key.Scope switch
        {
            0 => key.Id == "root:" + Actor,
            -1 => SelfRows.Actor(key) == Actor || JobRows.DeadlineActor(key) == Actor,
            InboxKey.OccurrenceScope => key.Id.StartsWith(Reference + "/", StringComparison.Ordinal) ||
                key.Id.StartsWith(OperatorEnvelope.OccurrencePrefix + Reference + "/", StringComparison.Ordinal),
            > 0 => JobRows.Actor(key) == Actor,
            _ => false
        };
    }

    /// <summary>What the node that this store is bound to decides about its workflows.</summary>
    internal sealed class OwnerBinding
    {
        internal ContributionBindings? Contributions { get; init; }
        internal Func<StartSpec, object, bool>? ValidateInlineMaterial { get; init; }
        internal Func<string, bool>? AllowsWriteFreeInlineCompletion { get; init; }
        internal object? InlineIssuer { get; init; }
    }

    /// <summary>The workflows that one batch touches, by actor and by reference.</summary>
    private sealed class WorkerRoots(IReadOnlyList<WorkerRoot> roots)
    {
        private readonly Dictionary<string, WorkerRoot> _actors = roots.ToDictionary(r => r.Actor, StringComparer.Ordinal);
        private readonly Dictionary<string, WorkerRoot> _references = roots.ToDictionary(r => r.Reference, StringComparer.Ordinal);
        internal WorkerRoot ForActor(string actor) => _actors.TryGetValue(actor, out var root) ? root : throw new RootShapeRefusal();
        internal WorkerRoot ForInput(InboxKey key)
        {
            var (name, creator) = InputBinding(key);
            var index = creator ? _actors : _references;
            return index.TryGetValue(name, out var root) && root.Owns(key) ? root : throw new RootShapeRefusal();
        }
    }

    internal sealed class RootHeaders(OwnerBinding owner, Func<string, CreationAddress, string>? childReference = null,
        Func<string, string>? childMessageHandle = null) : IRootDispatchHeaders
    {
        public (string Tenant, string Reference) Creator(Message creator)
        {
            if (creator.FoundationRootBinding is not { } binding || binding.Actor != creator.Target.Id ||
                creator.TargetCreation != 1 || creator.InboxKey != new InboxKey("root:" + binding.Actor))
                throw new InvalidOperationException("The polled creator needs its admitted root identity.");
            return (binding.Tenant, binding.Reference);
        }

        public bool SupportsChildren => childReference is not null;
        public Func<string, string>? ChildMessageHandle => childMessageHandle;
        public string? ChildReference(string tenant, CreationAddress address) => childReference?.Invoke(tenant, address);

        public Func<StartSpec, object, bool>? ValidateInlineMaterial => owner.ValidateInlineMaterial;
        public bool AllowsWriteFreeInlineCompletion(string tenant) =>
            owner.AllowsWriteFreeInlineCompletion?.Invoke(tenant) != false;
        public object? InlineIssuer => owner.InlineIssuer;

        public FoundationDispatchHeader Checkpoint(InstanceRow row) =>
            throw new InvalidOperationException("PostgreSQL must load the root's public header with its checkpoint.");
    }

    private static (string Name, bool Creator) InputBinding(InboxKey key)
    {
        if (key.Match is null && key.Scope == 0 && key.Id.StartsWith("root:", StringComparison.Ordinal)) return (key.Id[5..], true);
        if (SelfRows.Actor(key) is { } self) return (self, true);
        if (JobRows.DeadlineActor(key) is { } deadline) return (deadline, true);
        if (JobRows.Actor(key) is { } job) return (job, true);
        if (key.Match is null && key.Scope == InboxKey.OccurrenceScope)
        {
            var start = OperatorEnvelope.IsOccurrence(key) ? OperatorEnvelope.OccurrencePrefix.Length : 0;
            var split = key.Id.IndexOf('/', start);
            if (split > start) return (key.Id[start..split], false);
        }
        throw new RootShapeRefusal();
    }

    internal OwnerBinding BindOwner(ContributionBindings? bindings = null)
    {
        lock (_workerBinding)
        {
            if (_owner is not null)
                throw new InvalidOperationException("The store is already bound to an owner.");
            if (RootSelfIssuer is null)
                throw new StoreFormatException("An owner reads the store's issuer key before it binds.");
            var owner = new OwnerBinding
            {
                Contributions = bindings, InlineIssuer = _inlineStarts,
                ValidateInlineMaterial = _inlineStarts?.Validate,
                AllowsWriteFreeInlineCompletion = _inlineStarts is null ? null : _inlineStarts.AllowsWriteFreeCompletion
            };
            Volatile.Write(ref _owner, owner);
            return owner;
        }
    }

    internal RootHeaders WorkerHeaders(OwnerBinding owner) => new(owner, _rootChildReference, _rootChildMessageHandle);

    // Every lookup is bounded by the requested actor IDs and input keys. The host retains no index of the partition's birth history.
    private async Task<WorkerRoots> ResolveWorkerRootsAsync(IEnumerable<string> actors, IEnumerable<InboxKey> inputs,
        CancellationToken token)
    {
        var actorIds = actors.ToHashSet(StringComparer.Ordinal);
        HashSet<string> references = new(StringComparer.Ordinal);
        foreach (var key in inputs)
        {
            var (name, creator) = InputBinding(key);
            (creator ? actorIds : references).Add(name);
        }
        if (actorIds.Count + references.Count == 0) return new([]);
        var ids = actorIds.ToArray();
        var refs = references.ToArray();
        // A stored birth never changes, so this needs no snapshot. The commit that follows refuses a store of another format.
        await using var db = create();
        await using var engine = EngineDialect.For(db).Open(db);
        var found = await OwnedWorkflows.FindAsync(engine, ids, refs, token);
        foreach (var root in found) RequireHome(root);
        return new(found);
    }

    private static void RequireHome(WorkerRoot root)
    {
        if (new InstanceRef(root.Actor).Partition != root.Partition) throw new RootShapeRefusal();
    }

    public bool CreationIdentityAvailable => _owner is not null;

    private async Task<IReadOnlyList<InstanceRow>> LoadWorkerRootsAsync(DbContext engine, IReadOnlyCollection<string> ids,
        CancellationToken token)
    {
        var loaded = await OwnedWorkflows.LoadAsync(engine, [.. ids.Distinct(StringComparer.Ordinal)], token);
        return [.. loaded.Select(row =>
        {
            RequireHome(row.Root);
            return WorkerRow(row.Root, row.Image);
        })];
    }

    private InstanceRow WorkerRow(WorkerRoot root, RootImage image)
    {
        var jobs = JobRegistry.Read(image.Jobs);
        var parked = image is { Status: InstanceStatus.Faulted, ParkAt: > 0, TerminalAt: null, TerminalRevision: null };
        if (image.NextJobGeneration is not { } generation || generation < 0 || jobs.Count != 0 && image.Status != InstanceStatus.Running && !parked)
            throw new RootShapeRefusal();
        {
            var lastGeneration = -1L;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var job in jobs)
            {
                if (job.Generation <= lastGeneration || job.Generation >= generation || !keys.Add(job.Key))
                    throw new RootShapeRefusal();
                lastGeneration = job.Generation;
            }
        }
        return new InstanceRow(image.Actor.Id, image.Model, image.Definition, image.Status, "null", image.Revision, image.Parent,
            Fault: image.Fault, History: image.History, Suspended: image.Suspended, StateVersion: image.StateVersion, Creation: image.Actor.Creation,
            StartIntent: root.Fingerprint, Jobs: image.Jobs, Children: image.Children,
            ParentCreation: image.Parent is not null ? 1 : 0).WithFoundationState(image.State)
            with
            {
                NextJobGeneration = generation,
                FoundationDispatchHeader = new(root.Tenant, root.Reference, new(image.TypeData, image.Labels))
                {
                    Terminal = image.TerminalRevision is { } revision && image.TerminalAt is { } at ? new(revision, at) : null
                }
            };
    }

    private sealed record ScopedMarks(WorkerRoot Root, long Epoch, IReadOnlyList<InboxKey> Seen, IReadOnlyList<InboxKey> Trial) : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken cancellationToken)
        {
            await using var engine = EngineDialect.For(db).Open(db);
            return await Mark(Seen, false) && await Mark(Trial, true);

            async Task<bool> Mark(IReadOnlyList<InboxKey> keys, bool trial)
            {
                foreach (var group in keys.GroupBy(key => key.Scope switch
                         {
                             -1 when JobRows.DeadlineActor(key) is not null => JobRows.Scope,
                             -1 => SelfRows.Scope,
                             > 0 => JobRows.Scope,
                             _ => key.Scope
                         }))
                {
                    var scope = group.Key;
                    var ids = group.Select(key => scope == JobRows.Scope ? JobRows.RowId(key) : key.Id).ToArray();
                    var count = await OwnedWorkflows.MarkAsync(engine, Root, Epoch, trial, scope, ids, cancellationToken);
                    if (count != ids.Length) return false;
                }
                return true;
            }
        }
    }

    private sealed record PreparedRoot(TurnCommit? JournalTurn, QualifiedRootCheckpoint Checkpoint);

    private sealed record RootCheckpoints(IReadOnlyList<QualifiedRootCheckpoint> Commands) : QualifiedRootCheckpoint(0)
    {
        internal IReadOnlyDictionary<string, long> Revisions { get; init; } = new Dictionary<string, long>();
        internal IReadOnlySet<string> DeferredJournal { get; init; } = new HashSet<string>();
        internal IReadOnlyList<AuthoredRootPublication> Publications { get; init; } = [];
        internal override long RevisionFor(string actor) => Revisions[actor];

        internal override bool WritesJournal(string actor) => DeferredJournal.Contains(actor);
        internal override async ValueTask CheckBeforeWriteAsync(ActorDb db, CancellationToken cancellationToken)
        {
            foreach (var command in Commands) await command.CheckBeforeWriteAsync(db, cancellationToken);
        }

        internal override async Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken cancellationToken)
        {
            if (Commands.Count > 0 && Commands.All(command => command is InlineRootCheckpoint { SharedStart: not null }))
                return await SharedStartWriter.TrySaveAsync(db, Commands.Cast<InlineRootCheckpoint>().ToArray(), cancellationToken);
            var turns = Commands.OfType<RootTurnCheckpoint>().ToArray();
            if (turns.Length > 0 && !await RootTurnWriter.TrySaveAsync(db, turns, cancellationToken)) return false;
            foreach (var command in Commands.Where(command => command is not RootTurnCheckpoint))
                if (!await command.BindCheckpointAsync(db, cancellationToken)) return false;
            return true;
        }
    }

    private sealed record MarkPreparation(CommitBatch Batch) : QualifiedRootCheckpoint(0)
    {
        internal async Task<RootCheckpoints> PrepareAsync(ActorDb db, CancellationToken token)
        {
            if (db.Database.CurrentTransaction is null)
                throw new StoreFormatException("The mark plan requires the pinned owned transaction.");
            var inputs = Batch.Seen.Concat(Batch.Trial).Select(InputBinding).ToLookup(input => input.Creator, input => input.Name);
            var (creators, references) = (inputs[true].Distinct(StringComparer.Ordinal).ToArray(), inputs[false].Distinct(StringComparer.Ordinal).ToArray());
            var matches = await EngineDialect.For(db).HoldFormatAndFindAsync(db, creators, references, token);
            foreach (var root in matches) RequireHome(root);
            var roots = new WorkerRoots(matches);
            return new RootCheckpoints(PrepareWorkerMarks(roots, Batch, Batch.Fenced.ToDictionary(fence => fence.Partition)));
        }

        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The marks were not prepared.");
    }

    private async ValueTask<Committed> CommitWorkerRootAsync(CommitBatch batch, long sentAt, CancellationToken cancellationToken)
    {
        var fences = batch.Fenced;
        if (fences.Count == 0 ||
            fences[0] != new PartitionFence(batch.Partition, batch.Epoch, batch.Position) || batch.ClearJobTrials.Count != 0 ||
            batch.PublicationReservation is not null ||
            batch.Turns.Select(t => t.Instance).Distinct().Count() != batch.Turns.Count) throw new RootShapeRefusal();
        StoreBatchRules.RequireDistinct(fences);
        if (batch.Turns.Count == 0 &&
            batch.Seen.Count + batch.Trial.Count > 0)
            return await CommitAsync(batch with { Seen = [], Trial = [] }, new MarkPreparation(batch), sentAt, cancellationToken);

        // The queue spends each tenant's rate permit. Promotion reserves one node slot for the entire write batch.
        using var promotions = _inlineStarts is { } inline && batch.Turns.Any(turn => turn.Command is StoreInMemoryActor)
            ? AdmissionPressure?.Begin(inline.Scope.Tenant, RootAdmissionKind.Start) : null;
        (CommitBatch Batch, RootCheckpoints Checkpoints, IReadOnlyDictionary<string, InlineRootResult>? InlineRefusals) prepared;
        try
        {
            prepared = await PrepareWorkerBatchAsync(batch, promotions, sentAt, cancellationToken);
            if (!await ProtectPreparedChildBirthsAsync(prepared.Checkpoints, cancellationToken)) return new(false, 0, []);
        }
        catch (RootShapeRefusal refusal)
        {
            // The writer refused the batch before any of its rows was written (an inline start's prepared record is
            // reused when the start is offered again), and the fence held. The owner rereads, and parks a turn it
            // refuses again, as it parks a turn its dispatch refuses (#6923).
            if (!await HoldsAfterFailureAsync(batch, cancellationToken)) return new(false, 0, []);
            throw new StoreShapeRefusal(refusal.Message, refusal);
        }
        catch (Exception error) when (error is not (OperationCanceledException or NotSupportedException) &&
            Classify(error) is { Failure: Failure.Definite or Failure.Transient } failure)
        {
            // Preparation comes before the commit tests the fence.
            if (!await HoldsAfterFailureAsync(batch, cancellationToken)) return new(false, 0, []);
            if (ReferenceEquals(error, failure)) throw;
            throw failure;
        }
        var shared = prepared.Checkpoints.Commands.OfType<InlineRootCheckpoint>().Where(command => command.SharedStart is not null).ToArray();
        if (shared.Length == 0)
        {
            var committed = await CommitAsync(prepared.Batch, prepared.Checkpoints, sentAt, cancellationToken);
            return committed.Landed && prepared.InlineRefusals is { Count: > 0 }
                ? committed with { InlineRefusals = prepared.InlineRefusals } : committed;
        }
        return await CommitWithSharedStartsAsync(prepared.Batch, prepared.Checkpoints, shared, prepared.InlineRefusals,
            [.. batch.Turns.Select(turn => turn.Instance)], sentAt, cancellationToken);
    }

    // Only the starts of the host's own scope share a commit: the write that goes with it is about that scope.
    private bool SharesCommit(TurnCommit turn) => turn.Command is StoreInMemoryActor { MustShareCommit: true } start && start.CanShareCommit(turn) &&
        _inlineStarts is { AtomicPrimary: not null, Scope: var scope } && RootOf(turn)?.Tenant == scope.Tenant;

    private async Task<(CommitBatch, RootCheckpoints, IReadOnlyDictionary<string, InlineRootResult>?)> PrepareWorkerBatchAsync(
        CommitBatch batch, RootAdmissionPressure.Attempt? promotions, long sentAt, CancellationToken cancellationToken)
    {
        var byPartition = batch.Fenced.ToDictionary(f => f.Partition);
        PartitionFence FenceFor(WorkerRoot root) =>
            byPartition.TryGetValue(root.Partition, out var fence) ? fence : throw new RootShapeRefusal();
        // A turn that writes its actor knows whose it is. Marks and settlements name only the actor or its messages.
        var roots = await ResolveWorkerRootsAsync(batch.Turns.Where(turn => RootOf(turn) is null).Select(turn => turn.Instance),
            batch.Seen.Concat(batch.Trial), cancellationToken);
        var commands = PrepareWorkerMarks(roots, batch, byPartition);
        var turns = new List<TurnCommit>();
        var revisions = new Dictionary<string, long>(StringComparer.Ordinal);
        var publications = new List<AuthoredRootPublication>();
        var positions = batch.Fenced.ToDictionary(fence => fence.Partition, fence => fence.Position);
        var deferred = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, InlineRootResult>? inlineRefusals = null;
        // The shared commits follow the rest of the batch, so their turns are prepared last, ordered by publication.
        var shared = batch.Turns.Where(SharesCommit).ToHashSet();
        var ordered = shared.Count == 0 ? batch.Turns
            : [.. batch.Turns.Where(turn => !shared.Contains(turn)), .. shared.GroupBy(turn => (turn.Row!.Model, turn.Row.Definition)).SelectMany(group => group)];
        foreach (var submitted in ordered)
        {
            var turn = submitted;
            var root = RootOf(turn) ?? roots.ForActor(turn.Instance);
            var fence = FenceFor(root);
            // Kept apart until the turn is prepared: a start that is refused publishes nothing.
            List<AuthoredRootPublication> authored = [];
            if (turn.FoundationRootPublications is { } tickets)
            {
                RootEventWaits.CollectPublications(root, turn, tickets, RootSelfIssuer ?? throw new RootShapeRefusal(), authored);
                turn = turn with { FoundationRootPublications = null };
            }
            PreparedRoot prepared;
            if (turn.Command is StoreInMemoryActor start)
            {
                try { promotions?.RequireInlinePromotion(fence.Partition); }
                catch (RootAdmissionRefused refusal)
                {
                    (inlineRefusals ??= new(StringComparer.Ordinal)).Add(turn.Instance,
                        new(InlineRootDisposition.Refused, RefusalReason: refusal.Admission.Reason));
                    continue;
                }
                TimeSpan Remaining()
                {
                    var worker = start.Origin.LeaseRemaining();
                    var commit = batch.Lease - System.Diagnostics.Stopwatch.GetElapsedTime(sentAt);
                    return worker < commit ? worker : commit;
                }
                if (await PrepareInMemoryActorAsync(root, turn, start, fence, shared.Contains(submitted), Remaining, cancellationToken) is not { } first)
                {
                    (inlineRefusals ??= new(StringComparer.Ordinal)).Add(turn.Instance, new(InlineRootDisposition.Refused));
                    continue;
                }
                prepared = first;
            }
            else prepared = PrepareWorkerTurn(root, turn, fence);
            publications.AddRange(authored);
            var checkpoint = prepared.Checkpoint;
            if (prepared.JournalTurn is { } journal)
            {
                if ((turn.Unsubscribe || turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0))
                    journal = RootEventWaits.Lower(root, turn, journal);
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
            commands.Add(WithContributions(checkpoint, turn.Contributions));
            if (turn.FoundationRetainedResponse is { } response)
                commands.Add(new RetainedRootResponseCheckpoint(root.Reference, response));
        }
        return (batch with { Turns = turns, Seen = [], Trial = [] },
            new RootCheckpoints(commands) { Revisions = revisions, DeferredJournal = deferred, Publications = publications }, inlineRefusals);
    }

    /// <summary>The actor that <paramref name="turn"/> writes, as its owner knows it. The writer finds the stored actor, or its start, only with the same tenant, reference and partition.</summary>
    private static WorkerRoot? RootOf(TurnCommit turn)
    {
        if (turn.Row is not { FoundationDispatchHeader: { } header, StartIntent: { } fingerprint }) return null;
        return new(header.Tenant, header.Reference, turn.Instance, new InstanceRef(turn.Instance).Partition, fingerprint);
    }

    private static List<QualifiedRootCheckpoint> PrepareWorkerMarks(WorkerRoots roots, CommitBatch batch,
        IReadOnlyDictionary<int, PartitionFence> byPartition)
    {
        var seen = batch.Seen.ToLookup(roots.ForInput);
        var trials = batch.Trial.ToLookup(roots.ForInput);
        var commands = new List<QualifiedRootCheckpoint>();
        foreach (var root in seen.Select(g => g.Key).Union(trials.Select(g => g.Key)))
        {
            if (!byPartition.TryGetValue(root.Partition, out var fence)) throw new RootShapeRefusal();
            commands.Add(new ScopedMarks(root, fence.Epoch, seen[root].ToArray(), trials[root].ToArray()));
        }
        return commands;
    }

    private static bool IsRootJobInput(InboxKey key) => key.Scope > 0 || JobRows.DeadlineActor(key) is not null;

    internal static bool SameInputs(IEnumerable<Message> inputs, IEnumerable<InboxKey> expected)
    {
        var keys = inputs.Select(m => m.InboxKey).ToArray();
        return keys.Length == expected.Count() &&
            keys.GroupBy(k => k.Scope).All(group => group.SequenceEqual(expected.Where(key => key.Scope == group.Key)));
    }

    private PreparedRoot PrepareWorkerTurn(WorkerRoot root, TurnCommit turn, PartitionFence fence)
    {
        // An operator's outcome entry without its command would wedge the root.
        if (turn.Command?.Operator is null && turn.Journal?.StartsWith("""{"Outcome":""", StringComparison.Ordinal) == true)
            throw new RootShapeRefusal();
        switch (turn.Command)
        {
            case TimeOutJob timeout: return PrepareJobTimeout(root, turn, timeout);
            case SettlementCommand settlement: return PrepareSettlement(root, turn, settlement);
            case ParkActor park when park.Covers(turn): return PreparePark(root, turn, park, fence);
            case ContinueActor next when next.Covers(turn): return PrepareLaterTurn(root, turn, next.Inputs, next.CommandsOnly, fence, next.EndsJob);
            case ApplyOperatorCommand apply when apply.Covers(turn): return PrepareLaterTurn(root, turn, [apply.Operator], apply.CommandsOnly, fence);
            case OperatorDecision decision: return PrepareOperatorDecision(root, turn, decision);
            case StartActor first when first.Covers(turn): return PrepareStart(root, turn, first.Start, fence);
            default: throw new RootShapeRefusal(); // Also a commit without a command, and one that does more than its command covers.
        }
    }

    /// <summary>A later turn of an actor that is not parked: one of its own, or an operator's command.</summary>
    private PreparedRoot PrepareLaterTurn(WorkerRoot root, TurnCommit turn, IReadOnlyList<Message> inputs, bool commandsOnly, PartitionFence fence,
        WorkerJobGrant? endsJob = null)
    {
        if (turn.Row is not { FoundationDispatchHeader: { } header } row ||
            turn.Contributions is { } contributions && !SupportsContributions(turn, contributions)) throw new RootShapeRefusal();
        var state = row.FoundationNullState ? null : row.State;
        var (stored, content) = EncodeRootContent(row.Model, row.Definition, state is null ? null : StableBodyMarker, row.StateVersion,
            header.Header.TypeData, header.Header.Labels, turn.Journal);
        var image = new InstanceRow(row.Id, "", "", row.Status, "null", row.Revision, null).WithFoundationState(stored);
        var relatives = PrepareRootChildEffects(root, row, turn.FoundationRootChildSends ?? [], fence);
        return new(new TurnCommit(row.Id, null, null, [], [], EncodeRootSends(root, turn.Sent), [], [], turn.Journal) { JobStarts = turn.JobStarts },
            new RootTurnCheckpoint(root, row, StoredState.Encode(image), content, state is null ? null : RootSelfContent.Encode(state),
                header.TerminalGrowth, inputs, commandsOnly, [.. turn.FoundationSelfRecalls?.Select(key => key.Id) ?? []], RootSelfIssuer)
            {
                ChildEffects = turn.FoundationCascade is { Entries: var entries } ? WithCascade(root, row, entries, relatives) : relatives,
                EndsJob = endsJob
            });
    }

    /// <summary>The first turn of an actor. The writer settles <paramref name="start"/>, if it still is the message that is stored.</summary>
    private PreparedRoot PrepareStart(WorkerRoot root, TurnCommit turn, Message start, PartitionFence fence)
    {
        var row = turn.Row!;
        if (turn.Contributions is { } contributions && !SupportsContributions(turn, contributions)) throw new RootShapeRefusal();
        var relatives = PrepareRootChildEffects(root, row, turn.FoundationRootChildSends ?? [], fence);
        var prepared = PrepareFirstRoot(root, start, fence, row, turn.Journal!);
        return WithRootChildEffects(prepared with { JournalTurn = prepared.JournalTurn! with { Sent = EncodeRootSends(root, turn.Sent), JobStarts = turn.JobStarts } }, relatives, row.Parent);
    }

    private Message[] EncodeRootSends(WorkerRoot root, IReadOnlyList<Message> sends)
    {
        var timed = JobRows.Encode(sends.Where(RootJobTicket.IsTimedSend).ToArray());
        var nextTimed = 0;
        return sends.Select(message => RootJobTicket.IsTimedSend(message) ? timed[nextTimed++] : SelfRows.Encode(RootSelfIssuer, root.Actor, message)).ToArray();
    }
}
