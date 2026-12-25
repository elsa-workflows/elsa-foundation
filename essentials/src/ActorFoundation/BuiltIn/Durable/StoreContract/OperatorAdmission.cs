using Kernel.Durable;
using Kernel.Runtime;
using Contract = Kernel.Foundation.Contracts;
using Kinds = Kernel.Durable.Kinds;

namespace Kernel.Foundation.Hosting;

/// <summary>Where a caller waits for the result of its command, and until when.</summary>
internal sealed record HeldReply(string Address, long Deadline);

/// <summary>A command for one workflow.</summary>
/// <param name="Operation">The caller's id for this command. The retention worker has none.</param>
/// <param name="Selection">What the operator saw when choosing the command, as the store's reads sealed it. Suspend and Resume take none.</param>
internal sealed record OperatorCommandRequest(string Tenant, string Reference, string Operation, string Kind, string? Selection)
{
    internal long? Due { get; init; }

    /// <summary>How long the receipt answers a repeat, when shorter than the store's window.</summary>
    internal TimeSpan? KeepFor { get; init; }

    /// <summary>A Terminate that also deletes the workflow once it ended.</summary>
    internal bool ThenDelete { get; init; }

    /// <summary>A Recover that tries the failed delivery again.</summary>
    internal bool RetryFailedDelivery { get; init; }

    /// <summary>A Delete by the retention worker, which the retention policy must allow.</summary>
    internal bool ByRetention { get; init; }

    /// <summary>Set when a caller waits for the command's result.</summary>
    internal HeldReply? Reply { get; init; }

    /// <summary>Refuses a repeat of an operation that went to another workflow. A command with a selection always does.</summary>
    internal bool ExactTarget { get; init; }
}

/// <summary>
/// The rules that admit an operator command. They are the same for every <see cref="IOperatorStore"/>. The workflow's owner checks the
/// command against the checkpoint again before it applies it.
/// </summary>
internal sealed class OperatorAdmission(IOperatorStore store, TimeSpan deduplicationWindow, RootAdmissionPressure? pressure)
{
    /// <summary>How many commands of one workflow may wait with a caller on the line.</summary>
    internal const int HeldCallerLimit = 64;

    private sealed class CallerIsLate : Exception;

    /// <summary>
    /// Admits the command. Null when its caller stopped waiting first; nothing is written then. <paramref name="reserved"/> is an
    /// attempt that the caller of this method already began.
    /// </summary>
    internal async Task<Contract.Admission?> AdmitAsync(OperatorCommandRequest command, CancellationToken token,
        RootAdmissionPressure.Attempt? reserved = null)
    {
        if (!IsWellFormed(command)) return Refuse();
        var windows = RootAdmissionWire.OperatorWindows(deduplicationWindow, command.KeepFor);
        // The retention worker paces itself.
        using var begun = reserved is not null || command.ByRetention ? null
            : pressure?.Begin(command.Tenant, RootAdmissionPressure.Operator(command.Kind));
        var attempt = reserved ?? begun;
        try
        {
            // A busy attempt can only find an earlier command, so it does not wait for the right to write.
            var admission = await store.RunAsync((transaction, ct) => AdmitAsync(transaction, command, windows, attempt, ct),
                readOnly: attempt?.IsBusy == true, token);
            if (admission.Outcome == Contract.AdmissionOutcome.Accepted) attempt?.Committed();
            return admission;
        }
        catch (CallerIsLate) { return null; }
    }

    private static async Task<Contract.Admission> AdmitAsync(IOperatorTransaction transaction, OperatorCommandRequest command,
        (long ReceiptMs, long ParkMs) windows, RootAdmissionPressure.Attempt? attempt, CancellationToken token)
    {
        attempt?.RolledBack(); // The store may run this again.
        var stale = Refuse(command.Selection is null ? null : Contract.RefusalReason.StaleSelection);

        FoundationTerminalStamp? ended = null;
        FoundationParkMark? parked = null;
        if (command.Selection is not null)
        {
            var cursor = await transaction.ReadSelectionCursorAsync(token);
            if (!TryOpenSelection(cursor, command, out ended, out parked)) return stale;
        }
        // The policy is locked before the workflow. Applying a policy locks in the same order.
        var retention = command.ByRetention ? await transaction.ReadRetentionAsync(command.Tenant, token) : null;
        if (await transaction.FindRootAsync(command.Tenant, command.Reference, exclusive: command.Reply is not null && attempt?.IsBusy != true, token)
            is not { } root) return stale;

        var operation = command.ByRetention
            ? OperatorEnvelope.RetentionOperation(command.Tenant, command.Reference, root.Creation, ended!, retention!.Revision)
            : command.Operation;
        var digest = OperatorEnvelope.Digest(operation, command.RetryFailedDelivery ? parked : null);
        if (attempt?.IsBusy == true)
        {
            if (await transaction.ReadReceiptAsync(command.Tenant, digest, liveOnly: true, token) is { } earlier) return Repeat(earlier);
            attempt.RequireCapacity();
        }

        // Lock the checkpoint before reading the receipt. If the command already ended the workflow, its receipt committed before the
        // owner could apply it.
        var target = await transaction.LockTargetAsync(root, command.Tenant, command.Reference, withHeader: command.ByRetention, token);
        if (await transaction.ReadReceiptAsync(command.Tenant, digest, liveOnly: true, token) is { } prior) return Repeat(prior);
        if (!await FitsAsync()) return stale;
        string? failedDelivery = null;
        if (command.RetryFailedDelivery)
        {
            failedDelivery = await transaction.ReadFailedDeliveryAsync(command.Tenant, command.Reference, parked!, token);
            if (failedDelivery is null) return stale;
        }
        if (command.Reply is { } reply)
        {
            if (await transaction.ReadClockAsync(token) >= reply.Deadline) throw new CallerIsLate();
            if (await transaction.HasHeldCallersAsync(root, HeldCallerLimit, token)) return Refuse(Contract.RefusalReason.NodeBusy);
        }

        var partition = new InstanceRef(root.Id).Partition;
        try { attempt?.Require(partition); }
        catch (RootAdmissionRefused)
        {
            // Another caller may have committed the same command since the read above.
            if (await transaction.ReadReceiptAsync(command.Tenant, digest, liveOnly: true, token) is not { } winner) throw;
            return Repeat(winner);
        }
        if (await transaction.TryWriteReceiptAsync(command.Tenant, digest, command.Reference, windows.ReceiptMs, token) is not { } until)
            return await transaction.ReadReceiptAsync(command.Tenant, digest, liveOnly: false, token) is { } other ? Repeat(other) : stale;

        var (id, header) = OperatorEnvelope.Encode(command, operation, digest, root.Creation, ended, parked,
            parked is null ? null : windows.ParkMs, failedDelivery);
        await transaction.EnqueueAsync(new(id, partition, root.Id, command.Kind, header, command.Due ?? 0, until, command.Reply?.Address), token);
        return new(Contract.AdmissionOutcome.Accepted, new Contract.ActorRef(command.Reference));

        Contract.Admission Repeat(string reference) =>
            reference != command.Reference && (command.ExactTarget || command.Selection is not null) ? stale
                : new(Contract.AdmissionOutcome.Duplicate, new Contract.ActorRef(reference));

        async Task<bool> FitsAsync()
        {
            if (target is not null) return Fits(command, target, ended, parked, retention);
            // Without a selection a workflow that waits for its first turn counts as running.
            if (command.Selection is not null) return false;
            if (await transaction.LockPendingCreatorAsync(command.Reference, token)) return true;
            // Its first turn may have committed since.
            return await transaction.LockTargetAsync(root, command.Tenant, command.Reference, withHeader: false, token) is { } born && Fits(command, born, null, null, null);
        }
    }

    private static bool IsWellFormed(OperatorCommandRequest command)
    {
        var selects = command.Kind is Kinds.Terminate or Kinds.Delete or Kinds.Recover;
        if (!selects && command.Kind is not (Kinds.Suspend or Kinds.Resume) || selects != (command.Selection is not null) ||
            !FoundationRootCreator.IsGeneratedReference(command.Reference)) return false;
        if (command.ByRetention) return command.Kind == Kinds.Delete && command.Reply is null;
        return FoundationMetadataLimits.IsOutsideMessageId(command.Operation) &&
            (!command.ThenDelete || command.Kind == Kinds.Terminate) &&
            (!command.RetryFailedDelivery || command.Kind == Kinds.Recover) &&
            // A later Recover could mature behind the messages it releases.
            (command.Kind != Kinds.Recover || command.Due is null && command.Reply is null) &&
            (command.Reply is not { } reply || selects && OperatorEnvelope.IsReply(reply.Address, reply.Deadline));
    }

    /// <summary>
    /// Reads what the operator selected: an ended workflow, a parked one, or a running one, which leaves both marks null. A Terminate or
    /// Delete may select a parked workflow. False when the selection is not this store's, not this workflow's, or not for this command.
    /// </summary>
    private static bool TryOpenSelection(FoundationReadCursor cursor, OperatorCommandRequest command, out FoundationTerminalStamp? ended,
        out FoundationParkMark? parked)
    {
        var (selection, tenant, reference) = (command.Selection!, command.Tenant, command.Reference);
        parked = null;
        ended = command.Kind == Kinds.Delete ? RootSelection.OpenTerminal(cursor, selection, tenant, reference) : null;
        if (ended is not null) return ended.Revision > 0;
        if (command.ByRetention) return false;
        parked = RootSelection.OpenPark(cursor, selection, tenant, reference) is { Revision: > 0, At: > 0 } mark ? mark : null;
        return parked is not null || command.Kind == Kinds.Terminate && RootSelection.MatchesRunning(cursor, selection, tenant, reference);
    }

    /// <summary>Whether the workflow still is what the operator selected and the command applies to it.</summary>
    private static bool Fits(OperatorCommandRequest command, OperatorTarget target, FoundationTerminalStamp? ended, FoundationParkMark? parked,
        IRetentionDecision? retention)
    {
        if (ended is not null)
            return target.Status != InstanceStatus.Running && target.Terminal == ended &&
                retention?.Allows(target.Header, target.Status, ended.At) != false;
        // A parked workflow accepts nothing else while an earlier command clears it.
        if (parked is not null)
            return target.Status == InstanceStatus.Faulted && target.Park == parked && target.Terminal is null && !target.Clearing &&
                (command.Kind != Kinds.Recover || !target.Suspended);
        if (target.Status == InstanceStatus.Running) return true;
        // A Terminate and delete also accepts a workflow that ended meanwhile. A parked one needs the selection of its Park.
        return command.ThenDelete && target.Status is InstanceStatus.Finished or InstanceStatus.Cancelled or InstanceStatus.Faulted &&
            (target.Park is null || target.Terminal is { Revision: > 0, At: > 0 });
    }

    private static Contract.Admission Refuse(Contract.RefusalReason? reason = null) => new(Contract.AdmissionOutcome.Refused, Reason: reason);
}
