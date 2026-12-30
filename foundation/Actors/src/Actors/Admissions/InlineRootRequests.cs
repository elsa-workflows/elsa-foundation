using Elsa.Actors.Durable;
using Elsa.Actors.Addressing;
using Elsa.Actors.Partitions;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Admissions;

/// <summary>Binds qualified inline starts to one installed owner, tenant, and host activation.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class InlineRootRequests(ActorCore.BoundScope scope, string actorType,
    Func<ActorCore.StartSpec, object, bool> validate, ProtectRootStartAsync protect)
{
    public string ActorType => actorType;

    /// <summary>When set, <see cref="StartCommittedAsync"/> commits a first turn together with its executable protection.</summary>
    public ProtectInlineCommitAsync? AtomicPrimaryProtection { get; init; }
    /// <summary>How many local owners of the ordinary partitions attach to this edge. Committed starts rotate over them.</summary>
    public int CommitOwners { get; init; } = 1;
    /// <summary>
    /// Whether the attached owners of the same partitions share their committed first turns: under load, the first turns that several owners
    /// commit at the same time go in one transaction (group commit). On by default; it applies only with
    /// <see cref="AtomicPrimaryProtection"/> and more than one owner.
    /// </summary>
    public bool GroupCommit { get; init; } = true;
    /// <summary>The default of <see cref="GroupCommitInFlight"/>.</summary>
    public const int DefaultGroupCommitInFlight = CommitGroup.DefaultInFlight;
    /// <summary>
    /// How many group commits may be in flight at once. A first turn that finds a free place commits at once; the others
    /// wait and go together. Without <see cref="GroupCommit"/> every first turn commits at once.
    /// </summary>
    public int GroupCommitInFlight { get; init; } = DefaultGroupCommitInFlight;
    /// <summary>The most first turns one group commit takes.</summary>
    public int GroupCommitStarts { get; init; } = CommitGroup.DefaultMaxStarts;
    /// <summary>
    /// How long a start's receipt answers a repeated operation. A host whose starts can also take durable admission sets
    /// the window of that admission here, because both routes keep one receipt per operation.
    /// </summary>
    public TimeSpan DeduplicationWindow { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Told of a start that ended Faulted and had no record yet when its caller was answered, because the save failed.</summary>
    public Action<ActorCore.StartSpec>? OnUnsavedFault { get; init; }

    private readonly object _gate = new();
    private readonly ActorCore.BoundScope? _additionalScope;
    private sealed record Owner(IInlineRootStore Store, InlineStartOwner Worker, Action<InstanceRef> Wake, HeldRootRequests? Replies);
    /// <summary>The owners of one partition group, or of the ordinary partitions. A group that is busy holds back no commit of another.</summary>
    private sealed class OwnerGroup
    {
        internal List<Owner> Owners { get; } = [];
        internal CommitGroup? Commits { get; set; }
        internal int NextCommitOwner { get; set; }
    }

    private readonly List<Owner> _owners = [];
    private readonly OwnerGroup[] _groups = [.. Enumerable.Range(0, PartitionGroups.Most + 1).Select(_ => new OwnerGroup())];
    private RootAdmissionPressure? _pressure;   // every owner of the host shares it
    private bool _closed;
    private int _pendingSettlements;
    private TaskCompletionSource? _settlementsDrained;

    /// <summary>Binds the primary scope and a second host-owned scope, whose runs are always recorded, to the same inline owner.</summary>
    /// <remarks>The installed format must explicitly support the additional scope. Configure it once with a distinct isolated tenant.</remarks>
    public InlineRootRequests(ActorCore.BoundScope scope, string actorType,
        Func<ActorCore.StartSpec, object, bool> validate, ProtectRootStartAsync protect,
        ActorCore.BoundScope additionalScope)
        : this(scope, actorType, validate, protect)
    {
        ArgumentNullException.ThrowIfNull(additionalScope);
        if (!additionalScope.IsHostIsolated || additionalScope.Tenant == scope.Tenant)
            throw new ArgumentException("The additional inline scope must name a distinct host-isolated tenant.", nameof(additionalScope));
        _additionalScope = additionalScope;
    }

    /// <param name="group">The partition group of the owner that uses <paramref name="store"/>.</param>
    /// <param name="owners">How many owners this host runs for that group.</param>
    internal Task PrepareAsync(IInlineRootStore store, int group, int owners, CancellationToken token)
    {
        if (store.AdmissionPressure is null) throw new InvalidOperationException("Inline starts require the host's admission pressure.");
        return store.EnableInlineRootsAsync(scope,
            (spec, material) => spec.Model == actorType &&
                validate(new(spec.Model, spec.Definition, spec.Input, spec.Ephemeral, (ActorCore.History)spec.History), material),
            protect, DeduplicationWindow, token, _additionalScope, AtomicPrimaryProtection,
            AtomicPrimaryProtection is not null && owners > 1 ? SharedCommitGroup(group) : null);
    }

    private CommitGroup SharedCommitGroup(int group)
    {
        // Without group commit every step finds a free place, so it commits at once and alone; the diagnostics still count.
        lock (_gate) return _groups[group].Commits ??= new(GroupCommitStarts, GroupCommit ? GroupCommitInFlight : int.MaxValue);
    }

    /// <summary>
    /// Diagnostics of the ordinary owners' group commit: group commits of two or more first-turn steps, the steps they took,
    /// and steps committed alone. Zero with one owner.
    /// </summary>
    public (long Groups, long GroupedSteps, long AloneSteps) GroupCommitCounts
    {
        get { lock (_gate) return _groups[0].Commits?.Counts ?? default; }
    }

    /// <summary>
    /// Diagnostics of the ordinary owners' first-turn commits: landed commits by their starts (buckets 1, 2, 3-4, 5-8, 9-16,
    /// 17-32, 33-64, 65+) and merged writes by their steps (index 1 holds 2 steps, ..., 8 holds 9 or more).
    /// </summary>
    public (long[] StartsPerCommit, long[] StepsPerGroup) GroupCommitSizes
    {
        get { lock (_gate) return _groups[0].Commits?.Sizes ?? (new long[8], new long[9]); }
    }

    /// <summary>Diagnostics: the first-turn steps of the ordinary owners that wait for the group commit in flight.</summary>
    public int GroupCommitWaiting
    {
        get { lock (_gate) return _groups[0].Commits?.Waiting ?? 0; }
    }

    /// <summary>Diagnostics: how many attached owners hold a partition, and so can take a start. Owners take partitions over time.</summary>
    public int OwnersHoldingPartitions
    {
        get { lock (_gate) return _owners.Count(owner => owner.Worker.Owns); }
    }

    /// <summary>How many instances the attached owners keep in memory, together. A diagnostic.</summary>
    public int ResidentActors
    {
        get { lock (_gate) return _owners.Sum(owner => owner.Worker.Resident); }
    }

    internal void Attach(IInlineRootStore store, InlineStartOwner worker, Action<InstanceRef> wake, HeldRootRequests? replies = null)
    {
        lock (_gate)
        {
            if (_closed || worker.Group == 0 && _groups[0].Owners.Count >= CommitOwners || _owners.Exists(owner => owner.Worker.SameWorkerAs(worker)))
                throw new InvalidOperationException("The local start edge received an unexpected owner attachment.");
            var owner = new Owner(store, worker, wake, replies);
            _owners.Add(owner);
            _groups[worker.Group].Owners.Add(owner);
            _pressure = store.AdmissionPressure;
        }
    }

    /// <summary>Stops new inline starts while the owner drains already admitted work.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _owners.Clear();
            foreach (var group in _groups) group.Owners.Clear();
        }
    }

    /// <summary>Waits for accepted additional-scope starts to finish settling after admission closes.</summary>
    public Task DrainSettlementsAsync(CancellationToken token)
    {
        lock (_gate)
        {
            if (!_closed) throw new InvalidOperationException("Close inline admissions before draining settlements.");
            return _pendingSettlements == 0 ? Task.CompletedTask :
                (_settlementsDrained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(token);
        }
    }

    /// <summary>Offers an exact start and its trusted local material to this owner, then observes its outcome.</summary>
    public ValueTask<InlineStartOutcome> StartAsync(string operationId, ActorCore.StartSpec start, object material,
        CancellationToken token) => StartCoreAsync(scope, operationId, start, material, null, token);

    /// <summary>
    /// Runs the first turn of a durable start on a local owner and commits it with its executable protection.
    /// The start itself is not Ephemeral: the outcome is Committed, Refused, Unavailable (nothing ran) or Unknown.
    /// Only a local owner that serves the partition group of the start takes it.
    /// </summary>
    public ValueTask<InlineStartOutcome> StartCommittedAsync(string operationId, ActorCore.StartSpec start, object material,
        CancellationToken token) => StartCommittedAsync(operationId, InlineStartRules.OneWayOperationDigest(operationId), start, material, token);

    /// <summary>As <see cref="StartCommittedAsync"/>, for a message that otherwise starts the run through the ingress.</summary>
    /// <param name="messageId">The id of that message. Whichever way takes it first, the other one recognises it.</param>
    public ValueTask<InlineStartOutcome> StartCommittedMessageAsync(string messageId, ActorCore.StartSpec start, object material,
        CancellationToken token) => StartCommittedAsync(messageId, FoundationRootCreator.OperationDigest(messageId), start, material, token);

    private ValueTask<InlineStartOutcome> StartCommittedAsync(string operationId, string receipt, ActorCore.StartSpec start, object material,
        CancellationToken token) => AtomicPrimaryProtection is not null && !start.Ephemeral
        ? StartCoreAsync(scope, operationId, start with { Ephemeral = true }, material, null, token, receipt)
        : ValueTask.FromResult(new InlineStartOutcome(InlineStartDisposition.Refused));

    /// <summary>As <see cref="StartCommittedMessageAsync"/>, and holds the caller until the run's first response or its end.</summary>
    /// <remarks>The response leaves after the commit that has it. Without a reply, the start outcome tells what became of the run.</remarks>
    public ValueTask<InlineHeldStartOutcome> StartCommittedHeldAsync(string messageId, ActorCore.StartSpec start, object material,
        long deadline, CancellationToken token) => AtomicPrimaryProtection is not null && !start.Ephemeral
        ? StartHeldCoreAsync(scope, messageId, start with { Ephemeral = true }, material, deadline, null, ValueTask.FromResult, token,
            FoundationRootCreator.OperationDigest(messageId))
        : ValueTask.FromResult(new InlineHeldStartOutcome(new(InlineStartDisposition.Refused), null));

    /// <summary>Offers an exact start and its trusted local material to the additional scope bound at composition.</summary>
    /// <remarks>Settlement of an accepted owner receipt continues when the caller stops waiting.</remarks>
    public async ValueTask<InlineStartOutcome> StartAdditionalAsync(string operationId, ActorCore.StartSpec start, object material,
        Func<InlineStartOutcome, ValueTask<InlineStartOutcome>> settle, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(settle);
        if (_additionalScope is { } additional) return await StartCoreAsync(additional, operationId, start, material, settle, token);
        var outcome = await settle(new(InlineStartDisposition.Refused));
        token.ThrowIfCancellationRequested();
        return outcome;
    }

    /// <summary>Offers an exact start and holds its first response through the owner's reply edge.</summary>
    /// <remarks>Without a reply, the start outcome tells what became of the run.</remarks>
    public ValueTask<InlineHeldStartOutcome> StartHeldAsync(string operationId, ActorCore.StartSpec start, object material,
        long deadline, CancellationToken token) =>
        StartHeldCoreAsync(scope, operationId, start, material, deadline, null, ValueTask.FromResult, token);

    /// <summary>As <see cref="StartHeldAsync"/>, for the additional scope.</summary>
    /// <remarks>The accepted owner settles even if the live observer leaves.</remarks>
    public ValueTask<InlineHeldStartOutcome> StartAdditionalHeldAsync(string operationId, ActorCore.StartSpec start, object material,
        long deadline, Func<InlineStartOutcome, ValueTask<InlineStartOutcome>> settle,
        Func<InlineStartOutcome, ValueTask<InlineStartOutcome>> settleUnqueued, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(settle);
        ArgumentNullException.ThrowIfNull(settleUnqueued);
        return StartHeldCoreAsync(_additionalScope, operationId, start, material, deadline, settle, settleUnqueued, token);
    }

    private async ValueTask<InlineHeldStartOutcome> StartHeldCoreAsync(ActorCore.BoundScope? selectedScope, string operationId,
        ActorCore.StartSpec start, object material, long deadline, Func<InlineStartOutcome, ValueTask<InlineStartOutcome>>? settle,
        Func<InlineStartOutcome, ValueTask<InlineStartOutcome>> settleUnqueued, CancellationToken token,
        string? commitReceipt = null)
    {
        HeldRootRequests? replies;
        lock (_gate) replies = _groups[0].Owners.FirstOrDefault()?.Replies;
        var offer = new InlineOffer(new(InlineStartDisposition.Unavailable));
        if (selectedScope is not { } held || replies is null)
        {
            var unavailable = await settleUnqueued(offer.Unqueued);
            token.ThrowIfCancellationRequested();
            return new(unavailable, null);
        }

        using var observer = CancellationTokenSource.CreateLinkedTokenSource(token);
        var unanswered = new TaskCompletionSource<InlineStartOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var issued = false;
        var enteredIssue = false;
        ActorCore.Reply reply;
        try
        {
            var response = replies.HoldInlineStartAsync(held, operationId, deadline, IssueAsync, observer.Token).AsTask();
            if (await Task.WhenAny(response, unanswered.Task) == unanswered.Task)
            {
                await observer.CancelAsync();
                await ((Task)response).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
                return new(await unanswered.Task, null);
            }
            reply = await response;
        }
        catch (Exception e)
        {
            // Holding the caller reads the database's clock, so it also fails in an outage that only keeps a fault from being saved.
            if (e is not OperationCanceledException && offer is { Accepted.Result: { } ended, Receipt: { } receipt } &&
                await Task.WhenAny(ended, Task.Delay(InlineStartRules.OneWayBudget, token)) == ended && LeavesUnanswered(await ended))
                return new(await receipt.WaitAsync(token), null);
            if (!enteredIssue || issued && offer.Accepted is null) await settleUnqueued(offer.Unqueued);
            throw;
        }
        if (offer.Accepted is not { } accepted)
        {
            var unqueued = await settleUnqueued(offer.Unqueued);
            token.ThrowIfCancellationRequested();
            return new(unqueued, reply.Error == "timeout" ? reply : null);
        }
        var unknown = new InlineStartOutcome(InlineStartDisposition.Unknown);
        // A running owner can send its authored response before it has a terminal outcome or a stored actor.
        if (!accepted.Result.IsCompleted) return new(unknown, reply);

        var observation = accepted.Result.IsCompletedSuccessfully ? ReadOutcome(accepted.Actor, accepted.Result.Result) : unknown;
        if (observation.Disposition is InlineStartDisposition.Volatile or InlineStartDisposition.Refused)
            observation = await offer.Receipt!.WaitAsync(token);
        if (accepted.Result.IsCompletedSuccessfully && LeavesUnanswered(accepted.Result.Result)) return new(observation, null);
        // A terminal no-actor response needs its exact durable outcome. An error can still report the live observer's deadline.
        return new(observation, observation.Disposition == InlineStartDisposition.Unknown && reply.Error is null ? null : reply);

        Task<ActorCore.Reply?> IssueAsync(HeldRootRequest caller, CancellationToken budget)
        {
            enteredIssue = true;
            offer = Offer(held, operationId, start, material, settle, budget, caller, commitReceipt);
            issued = true;
            if (offer is { Accepted: { } accepted, Receipt: { } receipt }) _ = WatchUnansweredAsync(accepted.Result, receipt);
            return Task.FromResult<ActorCore.Reply?>(offer.Accepted is null ? new(null, null, Error: "not admitted") : null);
        }

        async Task WatchUnansweredAsync(Task<InlineRootResult> result, Task<InlineStartOutcome> receipt)
        {
            if (LeavesUnanswered(await result)) unanswered.TrySetResult(await receipt);
        }

        // The owner sends no reply for a start it refused, nor for a fault it could not save.
        static bool LeavesUnanswered(InlineRootResult result) => result.Disposition == InlineRootDisposition.Refused || IsUnsavedFault(result);
    }

    private async ValueTask<InlineStartOutcome> StartCoreAsync(ActorCore.BoundScope selectedScope, string operationId,
        ActorCore.StartSpec start, object material, Func<InlineStartOutcome, ValueTask<InlineStartOutcome>>? settle, CancellationToken token,
        string? commitReceipt = null)
    {
        var offer = Offer(selectedScope, operationId, start, material, settle, token, commitReceipt: commitReceipt);
        if (offer.Receipt is not { } receipt)
        {
            // Before the queue accepts work, a cancelled caller still has a definite no-actor outcome.
            var outcome = settle is null ? offer.Unqueued : await settle(offer.Unqueued);
            token.ThrowIfCancellationRequested();
            return outcome;
        }

        try { return await receipt.WaitAsync(InlineStartRules.OneWayBudget, token); }
        catch (TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            // Queueing succeeded. The owner can settle later, so the caller cannot retry it as a shed request.
            return new(InlineStartDisposition.Unknown);
        }
    }

    private readonly record struct InlineOffer(InlineStartOutcome Unqueued, Task<InlineStartOutcome>? Receipt = null,
        (ActorCore.ActorRef Actor, Task<InlineRootResult> Result)? Accepted = null);

    private InlineOffer Offer(ActorCore.BoundScope selectedScope,
        string operationId, ActorCore.StartSpec start, object material, Func<InlineStartOutcome, ValueTask<InlineStartOutcome>>? settle,
        CancellationToken token, HeldRootRequest? held = null, string? commitReceipt = null)
    {
        if (token.IsCancellationRequested) return new(new(InlineStartDisposition.Unavailable));
        if (start.Type != actorType || InlineStartRules.CreateInlineSpec(operationId, start) is not { } trusted || !validate(start, material))
            return new(new(InlineStartDisposition.Refused));
        // Only a run that is saved with its first turn goes to a group. Others, such as test runs, stay with the ordinary owners.
        // The host's rule runs outside the gate, because every other start waits for that.
        var group = _groups[commitReceipt is not null && Volatile.Read(ref _pressure) is { } pressure ? pressure.GroupOf(selectedScope.Tenant, trusted) : 0];
        lock (_gate)
        {
            if (token.IsCancellationRequested) return new(new(InlineStartDisposition.Unavailable));
            var owners = group.Owners;
            if (owners.Count == 0) return new(new(InlineStartDisposition.Unavailable));
            if (commitReceipt is not null && owners.Count > 1)
            {
                var startAt = group.NextCommitOwner % owners.Count;
                group.NextCommitOwner = startAt + 1;
                for (var offset = 0; offset < owners.Count; offset++)
                {
                    var outcome = OfferTo(owners[(startAt + offset) % owners.Count]);
                    // The owners of a group share its limits, so another owner would refuse for the same reason.
                    if (outcome.Receipt is not null || outcome.Unqueued.RefusalReason is not null) return outcome;
                }
                return new(new(InlineStartDisposition.Unavailable));
            }
            return OfferTo(owners[0]);
        }

        InlineOffer OfferTo(Owner owner)
        {
            using var attempt = owner.Store.AdmissionPressure!.BeginInlineStart(selectedScope.Tenant, owner.Worker.Group);
            try { attempt.RequireInlineStart(); }
            catch (RootAdmissionRefused refusal)
            {
                var admission = refusal.Admission;
                return new(new(InlineStartDisposition.Unavailable)
                    { RefusalReason = admission.Reason, RetryAfter = admission.RetryAfter });
            }
            if (owner.Store.QueueInlineRoot(owner.Worker, operationId, trusted with { InlineCommitOperation = commitReceipt }, material, owner.Wake, selectedScope, held) is not { } admitted)
                return new(new(InlineStartDisposition.Unavailable));
            // Queued authored work spends its start permit even if it finishes without a checkpoint.
            attempt.Committed();
            var outcome = ReadOutcomeAsync(admitted.Reference, admitted.Outcome, start);
            if (settle is null) return new(default, outcome, admitted);
            _pendingSettlements++;
            return new(default, SettleAcceptedAsync(outcome, settle), admitted);
        }
    }

    private async Task<InlineStartOutcome> SettleAcceptedAsync(Task<InlineStartOutcome> outcome,
        Func<InlineStartOutcome, ValueTask<InlineStartOutcome>> settle)
    {
        try
        {
            // The owner can finish before Offer releases its gate. Start the persistence callback outside it.
            var result = await outcome.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            return await settle(result);
        }
        finally
        {
            lock (_gate)
                if (--_pendingSettlements == 0) _settlementsDrained?.TrySetResult();
        }
    }

    private async Task<InlineStartOutcome> ReadOutcomeAsync(ActorCore.ActorRef actor, Task<InlineRootResult> outcome, ActorCore.StartSpec start)
    {
        var result = await outcome;
        if (IsUnsavedFault(result)) OnUnsavedFault?.Invoke(start);
        return ReadOutcome(actor, result);
    }

    private static bool IsUnsavedFault(InlineRootResult result) =>
        result is { Disposition: InlineRootDisposition.WriteFree, Status: InstanceStatus.Faulted };

    private static InlineStartOutcome ReadOutcome(ActorCore.ActorRef actor, InlineRootResult result)
    {
        var status = (ActorCore.ActorStatus?)result.Status;
        return result.Disposition switch
        {
            InlineRootDisposition.WriteFree => new(InlineStartDisposition.Volatile, Status: status),
            InlineRootDisposition.Committed => new(InlineStartDisposition.Committed, actor, status),
            InlineRootDisposition.Refused => new(InlineStartDisposition.Refused) { RefusalReason = result.RefusalReason },
            InlineRootDisposition.OwnershipLost => new(InlineStartDisposition.Unknown),
            _ => throw new InvalidOperationException("The local owner returned an unknown start outcome.")
        };
    }
}
