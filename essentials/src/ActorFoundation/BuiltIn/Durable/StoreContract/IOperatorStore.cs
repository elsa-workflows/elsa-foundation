using Kernel.Durable;

namespace Kernel.Foundation.Hosting;

/// <summary>
/// Commands that an operator, or the retention worker, sends to one workflow. <see cref="OperatorAdmission"/> holds the rules; a store
/// supplies transactions and rows. An exception rolls a transaction back. A store may run the work again after it lost a lock, so the
/// work must not keep anything from an earlier run.
/// </summary>
internal interface IOperatorStore
{
    /// <summary>
    /// Runs <paramref name="work"/> in one transaction and commits it. With <paramref name="readOnly"/> the work writes nothing and the
    /// store does not wait for the right to write.
    /// </summary>
    Task<T> RunAsync<T>(Func<IOperatorTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token);
}

/// <summary>One open transaction on operator commands.</summary>
internal interface IOperatorTransaction : IRootTargetTransaction
{
    /// <summary>What opens the selections that this store's reads sealed.</summary>
    Task<FoundationReadCursor> ReadSelectionCursorAsync(CancellationToken token);

    /// <summary>The tenant's retention policy, kept as it is until the transaction ends.</summary>
    Task<IRetentionDecision> ReadRetentionAsync(string tenant, CancellationToken token);

    /// <summary>
    /// The workflow that the operation's receipt names, or null. With <paramref name="liveOnly"/>, only while the receipt lives.
    /// </summary>
    Task<string?> ReadReceiptAsync(string tenant, string digest, bool liveOnly, CancellationToken token);

    /// <summary>Proof of the one delivery that parked the workflow at <paramref name="park"/>, or null when there is no such delivery.</summary>
    Task<string?> ReadFailedDeliveryAsync(string tenant, string reference, FoundationParkMark park, CancellationToken token);

    /// <summary>Whether at least <paramref name="limit"/> commands of the workflow wait with a caller on the line.</summary>
    Task<bool> HasHeldCallersAsync(CreationAddress root, int limit, CancellationToken token);

    /// <summary>
    /// Writes the operation's receipt for <paramref name="windowMs"/> and returns when it ends. Null, and nothing written, when a live
    /// receipt already holds the operation.
    /// </summary>
    Task<long?> TryWriteReceiptAsync(string tenant, string digest, string reference, long windowMs, CancellationToken token);
}

/// <summary>A retention policy as it stands when a cleanup is admitted.</summary>
internal interface IRetentionDecision
{
    long Revision { get; }

    /// <summary>Whether the policy covers this kind of workflow and its time to be kept has passed.</summary>
    bool Allows(string? header, InstanceStatus status, long endedAt);
}
