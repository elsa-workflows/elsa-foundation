using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore : IInlineRootStore
{
    private sealed record InlineStarts(ActorCore.BoundScope Scope, byte[] Key,
        Func<StartSpec, object, bool> Validate, ProtectRootStartAsync Protect, TimeSpan ReceiptWindow,
        ActorCore.BoundScope? AdditionalScope, ProtectInlineWriteAsync? AtomicPrimary,
        CommitGroup? CommitGroup)
    {
        internal ActorCore.BoundScope? ScopeFor(string tenant) => tenant == Scope.Tenant ? Scope :
            tenant == AdditionalScope?.Tenant ? AdditionalScope : null;

        internal bool AllowsWriteFreeCompletion(string tenant) => tenant != AdditionalScope?.Tenant;
    }
    private InlineStarts? _inlineStarts;

    RootAdmissionPressure? IInlineRootStore.AdmissionPressure => AdmissionPressure;

    Task IInlineRootStore.EnableInlineRootsAsync(ActorCore.BoundScope scope, Func<StartSpec, object, bool> validate, ProtectRootStartAsync protect,
        TimeSpan receiptWindow, CancellationToken token, ActorCore.BoundScope? additionalScope,
        ProtectInlineCommitAsync? atomicPrimary, CommitGroup? commitGroup) =>
        EnableInlinePromotionAsync(scope, validate, protect, receiptWindow, token, additionalScope, SharedTransactions.Opened(atomicPrimary), commitGroup);

    (ActorCore.ActorRef Reference, Task<InlineRootResult> Outcome)? IInlineRootStore.QueueInlineRoot(InlineStartOwner worker, string operationId, StartSpec start,
        object material, Action<InstanceRef>? wake, ActorCore.BoundScope? selectedScope, HeldRootRequest? held) =>
        QueueInlineRoot(worker, operationId, start, material, wake, selectedScope, held);

    internal async Task EnableInlinePromotionAsync(ActorCore.BoundScope scope, Func<StartSpec, object, bool> validate,
        ProtectRootStartAsync protect, TimeSpan receiptWindow, CancellationToken token,
        ActorCore.BoundScope? additionalScope = null, ProtectInlineWriteAsync? atomicPrimary = null, CommitGroup? commitGroup = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(validate);
        ArgumentNullException.ThrowIfNull(protect);
        ArgumentOutOfRangeException.ThrowIfLessThan(receiptWindow, TimeSpan.FromMilliseconds(1));
        if (additionalScope?.Tenant == scope.Tenant)
            throw new ArgumentException("The additional inline scope must name a tenant of its own.", nameof(additionalScope));
        await using var db = create();
        await using var transaction = await Database.BeginAsync(db, readOnly: false, token);
        var issuer = await LockFormatAndReadIssuerKeyAsync(db, token);
        await transaction.CommitAsync(token);
        lock (_workerBinding)
        {
            if (_owner is not null || _inlineStarts is not null)
                throw new InvalidOperationException("Configure inline starts once before binding the worker.");
            _inlineStarts = new(scope, issuer, validate, protect, receiptWindow,
                additionalScope, atomicPrimary,
                atomicPrimary is null ? null : commitGroup);
        }
    }

    internal (ActorCore.ActorRef Reference, Task<InlineRootResult> Outcome)? QueueInlineRoot(InlineStartOwner worker, string operationId,
        ActorCore.StartSpec spec, object material) => InlineStartRules.CreateInlineSpec(operationId, spec) is { } start
        ? QueueInlineRoot(worker, operationId, start, material, wake: null)
        : null;

    internal (ActorCore.ActorRef Reference, Task<InlineRootResult> Outcome)? QueueInlineRoot(InlineStartOwner worker, string operationId,
        StartSpec start, object material, Action<InstanceRef>? wake, ActorCore.BoundScope? selectedScope = null, HeldRootRequest? held = null)
    {
        if (_inlineStarts is not { } inline || !ReferenceEquals(_owner?.InlineIssuer, inline)) return null;
        var scope = selectedScope ?? inline.Scope;
        if (!ReferenceEquals(inline.ScopeFor(scope.Tenant), scope) ||
            held is not null && held.Tenant != scope.Tenant) return null;
        var name = scope.Tenant + "_" + Guid.NewGuid().ToString("N");
        if (worker.TryPlaceQualifiedInlineStart(name, start, material, inline, AdmissionPressure, Bind, held) is not { } selected)
            return null;
        var (creator, receipt) = selected;
        wake?.Invoke(creator.Target);
        return (new(creator.FoundationRootBinding!.Value.Reference), receipt);

        Message Bind(InstanceRef actor)
        {
            var reference = FoundationRootCreator.ReferenceFor(inline.Key, scope.Tenant, new(actor.Id, 1));
            return PreparedStartRules.InlineCreator(actor, operationId, start, held?.Address)
                with { FoundationRootBinding = (actor.Id, scope.Tenant, reference) };
        }
    }

    /// <summary>
    /// The commit that writes an actor that was started in memory. Null when the start is refused: the caller then stores the start first, and the
    /// actor runs from there.
    /// </summary>
    /// <param name="shared">Whether the start shares its transaction with other starts and with the host's protection of their executables.</param>
    private async Task<PreparedRoot?> PrepareInMemoryActorAsync(WorkerRoot root, TurnCommit turn, StoreInMemoryActor command, PartitionFence fence,
        bool shared, Func<TimeSpan> leaseRemaining, CancellationToken token)
    {
        if (_inlineStarts is not { } installed || installed.ScopeFor(root.Tenant) is not { } scope || !command.Covers(turn)) throw RootShape();
        if (command.MustShareCommit && !shared) return null;
        var creator = command.Origin.Creator;
        var spec = creator.Start!;
        var prepared = command.Park is null ? PrepareStart(root, turn, creator, fence) : PrepareFirstRoot(root, creator, fence, turn.Row!, turn.Journal!);
        var first = (FirstRootCheckpoint)prepared.Checkpoint;
        var children = first.ChildEffects;
        if (children is { Starts.Length: > 0, PendingBirths: null }) return null;

        if (shared)
        {
            var cutoff = PreparedStartRules.OneWayDeadline(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            // The receipt is keyed like that of a stored start, not like the start in memory, so both ways of starting see each other's
            // starts of one operation.
            var receipt = new PreparedRootStart(root.Tenant, root.Reference, root.Actor, fence.Partition,
                spec.InlineCommitOperation!, root.Fingerprint, cutoff, turn.Row!.Revision);
            var pending = PreparedStartRules.Offer(receipt, spec, installed.Key);
            return prepared with { Checkpoint = Checkpoint(receipt, pending) with { SharedStart = pending } };
        }

        PreparedRootStart stage;
        PendingRootStart offer;
        var remaining = leaseRemaining();
        if (remaining <= TimeSpan.Zero) return null;
        if (remaining > InlineStartRules.OneWayBudget) remaining = InlineStartRules.OneWayBudget;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(remaining);
        try
        {
            if (await PrepareAsync(budget.Token) is not { } ready) return null;
            (stage, offer, var providerWindow) = ready;
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            var timeLeft = (providerWindow < remaining ? providerWindow : remaining) - elapsed;
            if (timeLeft <= TimeSpan.Zero) return null;
            budget.CancelAfter(timeLeft);
            if (!await PreparedStartRules.ProtectAsync(installed.Protect, offer, budget.Token) ||
                children is { PendingBirths: not null } &&
                !await PreparedStartRules.ProtectAsync((_, ct) => ProtectChildrenAsync(children, ct), offer, budget.Token))
            {
                await DisarmAsync(stage, offer.Issuance, budget.Token);
                return null;
            }
            budget.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && budget.IsCancellationRequested)
        {
            return null;
        }

        if (leaseRemaining() <= TimeSpan.Zero) return null;
        return prepared with { Checkpoint = Checkpoint(stage, offer) };

        InlineRootCheckpoint Checkpoint(PreparedRootStart start, PendingRootStart authorized) =>
            new(first, scope, start, authorized.Issuance, (long)installed.ReceiptWindow.TotalMilliseconds, fence.Epoch, command.Origin.LeaseRemaining)
            {
                Kept = command.Park is { } park ? KeptInMemory(root, creator, park) : null
            };

        async ValueTask<bool> ProtectChildrenAsync(RootChildEffects effects, CancellationToken ct)
        {
            try { return await ProtectRootChildEffectsAsync([effects], ct); }
            catch (StoreException error) when (error.Failure == Failure.Definite) { return false; }
        }

        async Task<(PreparedRootStart, PendingRootStart, TimeSpan)?> PrepareAsync(CancellationToken ct)
        {
            await using var db = create();
            await using var transaction = await Database.BeginAsync(db, readOnly: false, ct);
            var store = await EngineDialect.For(db).HoldFormatAsync(db, ct);
            var (now, issuer) = (store.Now, (store.Issuer ?? throw StoreIssuer.Missing()).Key);
            if (!issuer.AsSpan().SequenceEqual(installed.Key))
                return null;
            var timeLeft = leaseRemaining();
            var serverLease = await ReadInlineLeaseUntilAsync(db, fence.Partition, fence.Epoch, fence.Position, ct);
            if (timeLeft.TotalMilliseconds < 1 || serverLease is null || serverLease <= now) return null;
            var deadline = Math.Min(serverLease.Value, checked(now + (long)Math.Min(timeLeft.TotalMilliseconds, remaining.TotalMilliseconds)));
            var preparation = new PreparedRootStart(root.Tenant, root.Reference, root.Actor,
                fence.Partition, FoundationRootCreator.OperationDigest(creator.Id), root.Fingerprint, deadline,
                turn.Row!.Revision);
            await using var engine = EngineDialect.For(db).Open(db);
            var priorDeadline = await db.ReadDeadlineAsync(engine, preparation, ct);
            if (priorDeadline <= now) return null;
            if (priorDeadline is { } prior) preparation = preparation with { Deadline = prior };
            var pending = PreparedStartRules.Offer(preparation, spec, issuer);
            if (priorDeadline is null) await db.RecordPreparationAsync(engine, preparation, StartLabels.Executable(spec), ct);
            await transaction.CommitAsync(ct);
            return (preparation, pending, TimeSpan.FromMilliseconds(preparation.Deadline - now));
        }

        async Task DisarmAsync(PreparedRootStart preparation, string issuance, CancellationToken ct)
        {
            await using var db = create();
            await using var transaction = await Database.BeginAsync(db, readOnly: false, ct);
            var issuer = await LockFormatAndReadIssuerKeyAsync(db, ct);
            if (PreparedStartRules.Verify(issuer, scope, new(preparation.Reference), issuance) != preparation) return;
            await using var engine = EngineDialect.For(db).Open(db);
            await db.RemovePreparationAsync(engine, preparation, ct);
            await transaction.CommitAsync(ct);
        }
    }

    /// <summary>The messages that an actor keeps from the time that it ran in memory, as they are stored.</summary>
    internal sealed record KeptMessages(IReadOnlyList<(Message Message, bool Failed)> Messages, ParkKeepReason Reason);

    private KeptMessages KeptInMemory(WorkerRoot root, Message creator, InMemoryPark park) => park.Before is null
        ? new([(EncodeFailedStart(root, creator), true)], ParkKeepReason.Consumed)
        : new([.. park.Inputs.Select(input => (EncodeRootSelf(root.Actor, input.Envelope), input.Failed))], ParkKeepReason.Arrived);

    internal sealed record InlineRootCheckpoint(FirstRootCheckpoint First, ActorCore.BoundScope Scope, PreparedRootStart Stage, string Issuance,
        long ReceiptWindow, long Epoch, Func<TimeSpan> LeaseRemaining) : QualifiedRootCheckpoint(First.JournalRevision)
    {
        /// <summary>What the actor keeps, when it failed.</summary>
        internal KeptMessages? Kept { get; init; }

        /// <summary>Set when the start shares its transaction with other starts and with the host's protection of their executables.</summary>
        internal PendingRootStart? SharedStart { get; init; }
        internal override ValueTask CheckBeforeWriteAsync(ActorDb db, CancellationToken token) => First.CheckBeforeWriteAsync(db, token);

        internal override async Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token)
        {
            if (LeaseRemaining() <= TimeSpan.Zero) return false;
            var dialect = EngineDialect.For(db);
            var store = await dialect.HoldFormatAsync(db, token);
            if (PreparedStartRules.Verify((store.Issuer ?? throw StoreIssuer.Missing()).Key, Scope, new(Stage.Reference), Issuance) != Stage)
                return false;
            if (await ReadInlineLeaseUntilAsync(db, Stage.Partition, Epoch, null, token) is not { } currentLease || currentLease <= store.Now)
                return false;
            await using var engine = dialect.Open(db);
            if (!await InlineBirths.TryCreateAsync(db, engine, Stage, StartLabels.Executable(First.Creator.Start), store.Now,
                checked(store.Now + ReceiptWindow), token))
                return false;
            FirstTurnWriter.AddWorkflow(db, engine, First);
            await engine.SaveChangesAsync(token);
            return await ChildWriter.TrySaveAsync(db, engine, Stage.Tenant, First.ChildEffects, token) &&
                (Kept is null || await TryKeepAsync(db, engine, Kept, token)) &&
                await dialect.ReadTimeAsync(db, token) < Math.Min(Stage.Deadline, currentLease) &&
                LeaseRemaining() > TimeSpan.Zero;
        }

        /// <summary>
        /// Keeps the messages that the workflow took so far, in their order, for its recovery. One that is not due yet stays in the inbox as any other.
        /// </summary>
        private async Task<bool> TryKeepAsync(ActorDb db, DbContext engine, KeptMessages kept, CancellationToken token)
        {
            if (kept.Messages.Any(input => input.Failed && input.Message.Due > db.FencedAt)) return false;
            var messages = kept.Messages.Select(input =>
            {
                var message = new StoredMessage
                {
                    Id = input.Message.InboxKey.Id, InboxScope = RootSelfScope, Target = Stage.Actor, Partition = Stage.Partition, Kind = input.Message.Kind,
                    Payload = input.Message.Payload, Sender = Stage.Actor, Due = input.Message.Due ?? 0
                };
                if (message.Due <= db.FencedAt) WorkflowInbox.Keep(message, kept.Reason);
                return message;
            }).ToArray();
            await EngineDialect.For(db).SaveMessagesAsync(engine, messages, token);
            return true;
        }
    }

    private static async Task<byte[]> LockFormatAndReadIssuerKeyAsync(ActorDb db, CancellationToken token) =>
        ((await EngineDialect.For(db).HoldFormatAsync(db, token)).Issuer ?? throw StoreIssuer.Missing()).Key;

    private static Task<long?> ReadInlineLeaseUntilAsync(ActorDb db, int partition, long epoch, long? position, CancellationToken token) =>
        (from placement in db.Partitions
         join node in db.Nodes on placement.Owner equals node.Id
         where placement.Id == partition && placement.Epoch == epoch && (position == null || placement.Position == position)
         select (long?)node.LeaseUntil).SingleOrDefaultAsync(token);
}
