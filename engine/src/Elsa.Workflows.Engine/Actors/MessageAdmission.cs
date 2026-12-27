using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;
using static Elsa.Workflows.Engine.Actors.RootAdmissionWire;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>A message for one workflow.</summary>
/// <param name="Id">The caller's id for this message. A repeat is answered as a duplicate while the receipt lives.</param>
internal sealed record DirectMessage(string Tenant, string Reference, string Id, string Kind, string? Payload)
{
    internal long? Due { get; init; }

    /// <summary>How long the receipt answers a repeat, when shorter than the store's window.</summary>
    internal TimeSpan? KeepFor { get; init; }

    /// <summary>Set when a caller waits for the workflow's answer.</summary>
    internal HeldReply? Reply { get; init; }

    /// <summary>The message of a held request, or null when its caller no longer waits.</summary>
    internal static DirectMessage? FromRequest(HeldRootRequest request, string reference, string kind, string? payload) =>
        !request.IsOpen || !ReplyTo.IsNode(request.Node) ? null
            : new(request.Tenant, reference, request.Caller.Id, kind, payload)
            {
                KeepFor = request.KeepFor, Reply = new(request.Address, request.Caller.Deadline)
            };
}

/// <summary>The rules that admit a message for one workflow. They are the same for every <see cref="IMessageStore"/>.</summary>
internal sealed class MessageAdmission(IMessageStore store, TimeSpan deduplicationWindow, RootAdmissionPressure? pressure)
{
    /// <summary>
    /// Admits the message. Null when its caller stopped waiting first; nothing is written then. <paramref name="reserved"/> is an
    /// attempt that the caller of this method already began.
    /// </summary>
    internal async Task<Contract.Admission?> AdmitAsync(DirectMessage message, CancellationToken token,
        RootAdmissionPressure.Attempt? reserved = null)
    {
        if (!FoundationRootCreator.IsGeneratedReference(message.Reference) || !FoundationMetadataLimits.IsOutsideMessageId(message.Id) ||
            !FoundationMetadataLimits.IsOrdinaryKind(message.Kind) || !FoundationMetadataLimits.FitsContent(message.Payload)) return Refuse();
        var windowMs = (long)ReceiptWindow(deduplicationWindow, message.KeepFor).TotalMilliseconds;
        using var begun = reserved is null ? pressure?.Begin(message.Tenant, RootAdmissionKind.Input) : null;
        var attempt = reserved ?? begun;
        // A busy attempt can only find an earlier message, so it does not wait for the right to write.
        var admission = await store.RunAsync((transaction, ct) => AdmitAsync(transaction, message, windowMs, attempt, ct),
            readOnly: attempt?.IsBusy == true, token);
        if (admission?.Outcome == Contract.AdmissionOutcome.Accepted) attempt?.Committed();
        return admission;
    }

    private static async Task<Contract.Admission?> AdmitAsync(IMessageTransaction transaction, DirectMessage message, long windowMs,
        RootAdmissionPressure.Attempt? attempt, CancellationToken token)
    {
        attempt?.RolledBack(); // The store may run this again.
        var (tenant, reference) = (message.Tenant, message.Reference);
        var digest = FoundationRootCreator.OperationDigest(message.Id);
        if (await transaction.FindRootAsync(tenant, reference, exclusive: false, token) is not { } root)
            return Refuse(Contract.RefusalReason.TargetMismatch);
        if (attempt?.IsBusy == true)
        {
            if (await HasReceiptAsync()) return Duplicate();
            attempt.RequireCapacity();
        }

        // Lock the checkpoint before reading the receipt, so the workflow cannot end between the two.
        var held = message.Reply is not null;
        var (exists, receives) = await FindReceiverAsync(transaction, root, tenant, reference, held, token);
        // An ended or retired workflow still answers a repeat of a message that it got.
        if (!receives) return await HasReceiptAsync() ? Duplicate() : Refuse(exists ? null : Contract.RefusalReason.TargetMismatch);
        if (message.Reply is { } reply && await transaction.ReadClockAsync(token) >= reply.Deadline) return null;

        var (header, body, kind) = EncodeDirect(message.Id, root.Creation, message.Kind, message.Payload, message.Due, held);
        if (!FitsEnvelope(header, body, message.Reply?.Address)) return await HasReceiptAsync() ? Duplicate() : Refuse();

        var partition = new InstanceRef(root.Id).Partition;
        try { attempt?.Require(partition); }
        catch (RootAdmissionRefused)
        {
            if (!await HasReceiptAsync()) throw;
            return Duplicate();
        }
        if (await transaction.TryAddReceiptAsync(reference, digest, windowMs, token) is not { } until) return Duplicate();
        await transaction.EnqueueAsync(new($"{reference}/{digest}/{Guid.NewGuid():N}", partition, root.Id, kind, header, body, message.Due ?? 0,
            until, message.Reply?.Address), token);
        return new(Contract.AdmissionOutcome.Accepted, new ActorCore.ActorRef(reference));

        Task<bool> HasReceiptAsync() => transaction.HasReceiptAsync(reference, digest, token);

        Contract.Admission Duplicate() => new(Contract.AdmissionOutcome.Duplicate, new ActorCore.ActorRef(reference));
    }

    /// <summary>
    /// Whether the workflow exists and takes an ordinary message now. It takes one while it runs or waits for its first turn, and a
    /// parked workflow keeps it for later. A caller that waits for an answer needs a workflow with a checkpoint that is not parked.
    /// </summary>
    internal static async Task<(bool Exists, bool Receives)> FindReceiverAsync(IRootTargetTransaction transaction, CreationAddress root,
        string tenant, string reference, bool held, CancellationToken token)
    {
        var target = await transaction.LockTargetAsync(root, tenant, reference, token);
        if (target is null && !held)
        {
            if (await transaction.LockPendingCreatorAsync(root, token)) return (true, true);
            // Its first turn may have committed since.
            target = await transaction.LockTargetAsync(root, tenant, reference, token);
        }
        return (target is not null, target is { Status: InstanceStatus.Running } ||
            !held && target is { Status: InstanceStatus.Faulted, Park: not null });
    }

    private static Contract.Admission Refuse(Contract.RefusalReason? reason = null) => new(Contract.AdmissionOutcome.Refused, Reason: reason);
}
