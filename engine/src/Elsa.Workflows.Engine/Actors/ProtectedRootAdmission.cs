using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>A start to protect and admit.</summary>
/// <param name="Operation">The caller's id for this start. Not used for an Event.</param>
/// <param name="KeepFor">How long the receipt answers a repeat, when shorter than the store's window.</param>
/// <param name="Reply">Set when a caller waits for the workflow's answer.</param>
/// <param name="EventTarget">Set when a published Event asks for this start.</param>
/// <param name="Triggered">Set when the start is due for a trigger that the runtime stored earlier: a timer, a schedule, an event, or a request to a standalone trigger.</param>
internal sealed record ProtectedStart(string Tenant, string Operation, StartSpec Spec, TimeSpan? KeepFor = null,
    HeldReply? Reply = null, string? EventTarget = null, bool Triggered = false)
{
    /// <summary>Whether a caller outside the engine asks for it now. Every other start was accepted before, and is never held back.</summary>
    internal bool IsFromOutside => EventTarget is null && !Triggered;

    internal string StoredOperation { get; } =
        EventTarget is not null ? ProtectedStartRules.EventOperation(EventTarget) :
        Reply is null ? ProtectedStartRules.OneWayOperation(Operation) : Operation;
}

/// <summary>
/// The rules of a start whose executable the host protects first. The host may keep that protection in another database, so the start
/// takes two transactions: the first records a preparation, and the second replaces it with the workflow's birth. They are the same
/// for every <see cref="IProtectedStartStore"/>.
/// </summary>
internal sealed class ProtectedRootAdmission(IProtectedStartStore store, TimeSpan deduplicationWindow, RootAdmissionPressure? pressure)
{
    private sealed class Expired : Exception;

    private sealed record Prepared(PreparedRootStart Stage, RootCreation Root, PendingRootStart Offer);

    /// <summary>
    /// Admits the start. Null when its deadline passed first; nothing is started then. <paramref name="wake"/> receives the new
    /// workflow after the commit, because its owner has not heard of the message.
    /// </summary>
    internal async Task<Contract.Admission?> AdmitAsync(ProtectedStart start, ProtectRootStartAsync protect, CancellationToken token,
        CancellationToken caller, Action<InstanceRef>? wake = null)
    {
        FoundationRootCreator.RequireCreator(start.Operation, start.Spec);
        var window = RootAdmissionWire.ReceiptWindow(deduplicationWindow, start.KeepFor);
        var digest = FoundationRootCreator.OperationDigest(start.StoredOperation);
        // The attempt keeps its place in the tenant's rate limit while the host protects the executable.
        using var attempt = start.IsFromOutside ? pressure?.BeginStart(start.Tenant) : pressure?.Begin(start.Tenant, RootAdmissionKind.TriggeredStart);
        try
        {
            // A busy attempt can only find an earlier start, so it does not wait for the right to write.
            var (started, prepared) = attempt?.IsBusy == true
                ? await store.ReadAsync(PrepareAsync, token)
                : await store.WriteAsync(PrepareAsync, token, caller);
            if (prepared is null) return Duplicate(started!);

            // No transaction is open here.
            var isProtected = await PreparedStartRules.ProtectAsync(protect, prepared.Offer, token);
            if (!isProtected)
            {
                (started, var late) = await store.WriteAsync((transaction, ct) => WithdrawAsync(transaction, prepared, ct), token, caller);
                if (late) return null;
                if (started is not null) return Duplicate(started);
                throw new RootAdmissionRefused(Contract.RefusalReason.TargetMismatch, TimeSpan.Zero);
            }
            try { started = await store.WriteAsync((transaction, ct) => StartAsync(transaction, prepared, ct), token, caller); }
            catch (RootAdmissionRefused refused)
            {
                await store.WriteAsync((transaction, ct) => CleanUpAsync(transaction, prepared, refused, ct), token, caller);
                throw;
            }
            if (started is not null) return Duplicate(started);

            attempt?.Committed();
            wake?.Invoke(prepared.Root.Creator.Target);
            return new(Contract.AdmissionOutcome.Accepted, new ActorCore.ActorRef(prepared.Root.Reference));
        }
        catch (Expired) { return null; }

        static Contract.Admission Duplicate(string reference) => new(Contract.AdmissionOutcome.Duplicate, new ActorCore.ActorRef(reference));

        Task<string?> FindStartedAsync(IProtectedStartTransaction transaction, bool settling, CancellationToken ct) => start.EventTarget is { } target
            ? transaction.FindEventStartedAsync(start.Tenant, target, start.Spec, settling, ct)
            : transaction.FindStartedAsync(start.Tenant, digest, ct);

        async Task<(string? Started, Prepared? Prepared)> PrepareAsync(IProtectedStartTransaction transaction, CancellationToken ct)
        {
            attempt?.RolledBack(); // The store may run this again.
            var now = await transaction.ReadClockAsync(ct);
            var deadline = start.Reply?.Deadline ?? PreparedStartRules.OneWayDeadline(now);
            if (now >= deadline) throw new Expired();
            if (await FindStartedAsync(transaction, settling: false, ct) is { } earlier) return (earlier, null);

            var issuer = await transaction.ReadIssuerAsync(ct);
            var (winner, root) = await RootStartAdmission.PlaceAsync(new(start.Tenant, start.StoredOperation, start.Spec) { Reply = start.Reply },
                issuer, attempt, stop => FindStartedAsync(transaction, settling: false, stop), ct);
            if (root is null) return (winner, null);

            var actor = root.Creator.Target;
            var stage = new PreparedRootStart(start.Tenant, root.Reference, actor.Id, actor.Partition, digest, root.Fingerprint, deadline);
            await transaction.RecordPreparationAsync(stage, StartLabels.Executable(start.Spec), ct);
            return (null, new(stage, root, PreparedStartRules.Offer(stage, start.Spec, issuer.Key)));
        }

        // Null when this start created the workflow; otherwise the workflow that an earlier start created.
        async Task<string?> StartAsync(IProtectedStartTransaction transaction, Prepared prepared, CancellationToken ct)
        {
            if (start.EventTarget is not null && await FindStartedAsync(transaction, settling: true, ct) is { } settled)
            {
                await transaction.TryRemovePreparationAsync(prepared.Stage, ct);
                return settled;
            }
            await RequireOpenAsync(transaction, prepared, ct);
            // Cleanup removes a preparation only after its deadline, so this start is late unless another one already won.
            if (!await transaction.TryRemovePreparationAsync(prepared.Stage, ct))
                return (start.EventTarget is null ? await FindStartedAsync(transaction, settling: false, ct) : null) ?? throw new Expired();

            var winner = await transaction.TryCreateRootAsync(start.Tenant, digest, prepared.Root, window, ct);
            if (start.EventTarget is { } target)
            {
                if (winner is not null) throw new StoreFormatException("An event start receipt has no settled target.");
                await transaction.SettleEventAsync(start.Tenant, target, start.Spec, prepared.Stage, ct);
            }
            // Expiry rolls everything back, so the preparation stays for cleanup and the host releases its protection.
            await RequireOpenAsync(transaction, prepared, ct);
            return winner;
        }

        // The refusal rolled back. Left behind, the preparation would keep the executable protected until cleanup finds it.
        async Task<bool> CleanUpAsync(IProtectedStartTransaction transaction, Prepared prepared, RootAdmissionRefused refused, CancellationToken ct)
        {
            // Left behind, the target would start its workflow as soon as the active one ends, however old the Event is by then.
            if (start.EventTarget is { } target && refused.Admission.Reason == Contract.RefusalReason.AlreadyRunning)
                await transaction.DropEventAsync(start.Tenant, target, ct);
            return await transaction.TryRemovePreparationAsync(prepared.Stage, ct);
        }

        // An Event keeps its answer after the deadline, because its target remembers which workflow it started.
        async Task<(string? Started, bool Late)> WithdrawAsync(IProtectedStartTransaction transaction, Prepared prepared, CancellationToken ct)
        {
            var winner = await FindStartedAsync(transaction, settling: true, ct);
            await transaction.TryRemovePreparationAsync(prepared.Stage, ct);
            var answered = start.EventTarget is not null && winner is not null;
            return (winner, !answered && await transaction.ReadClockAsync(ct) >= prepared.Stage.Deadline);
        }
    }

    private static async Task RequireOpenAsync(IProtectedStartTransaction transaction, Prepared prepared, CancellationToken token)
    {
        if (await transaction.ReadClockAsync(token) >= prepared.Stage.Deadline) throw new Expired();
    }

    /// <summary>
    /// Starts the workflow that an Event target asks for, within the budget of a one-way start. <paramref name="read"/> returns the
    /// target while it waits, or the workflow it already started. A target that is refused because of a workflow that is active is gone.
    /// </summary>
    internal async Task<Contract.Admission> AdmitEventAsync(string tenant, string target, Func<EventStartTarget, ActorCore.StartSpec> start,
        Func<CancellationToken, Task<(EventStartTarget? Pending, string? Settled)>> read, ProtectRootStartAsync protect, CancellationToken caller,
        Action<InstanceRef>? wake = null)
    {
        if (!FoundationRootCreator.IsGeneratedReference(target)) return new(Contract.AdmissionOutcome.Refused);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(caller);
        budget.CancelAfter(ProtectedStartRules.OneWayBudget);
        try
        {
            var (pending, settled) = await read(budget.Token);
            if (settled is not null) return new(Contract.AdmissionOutcome.Duplicate, new ActorCore.ActorRef(settled));
            var selected = start(pending ?? throw new StoreFormatException("The event start target neither waits nor is settled."));
            var spec = new StartSpec(selected.Type, selected.TypeData, selected.Input, Ephemeral: selected.Ephemeral,
                History: (History)selected.History) { ExclusiveKey = selected.ExclusiveKey };
            return await AdmitAsync(new(tenant, target, spec, EventTarget: target), protect, budget.Token, caller, wake) ?? Unavailable();
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !caller.IsCancellationRequested) { return Unavailable(); }
        catch (RootAdmissionRefused refusal) { return refusal.Admission; }
        catch (MetadataLimitExceeded) { return new(Contract.AdmissionOutcome.Refused); }

        static Contract.Admission Unavailable() => new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.NodeBusy,
            RetryAfter: TimeSpan.FromSeconds(1));
    }
}
