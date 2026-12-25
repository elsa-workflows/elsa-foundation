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
internal interface IOperatorTransaction
{
    /// <summary>The store's clock, in Unix milliseconds.</summary>
    Task<long> ReadClockAsync(CancellationToken token);

    /// <summary>What opens the selections that this store's reads sealed.</summary>
    Task<FoundationReadCursor> ReadSelectionCursorAsync(CancellationToken token);

    /// <summary>The tenant's retention policy, kept as it is until the transaction ends.</summary>
    Task<IRetentionDecision> ReadRetentionAsync(string tenant, CancellationToken token);

    /// <summary>
    /// The workflow that a reference names, or null. With <paramref name="exclusive"/>, others that ask the same wait until this
    /// transaction ends.
    /// </summary>
    Task<CreationAddress?> FindRootAsync(string tenant, string reference, bool exclusive, CancellationToken token);

    /// <summary>
    /// The workflow's committed checkpoint, or null when it has none or is retired. It does not change until the transaction ends.
    /// Only <paramref name="withHeader"/> reads its header.
    /// </summary>
    Task<OperatorTarget?> LockTargetAsync(CreationAddress root, string tenant, string reference, bool withHeader, CancellationToken token);

    /// <summary>Whether the workflow's first message still waits. It is not consumed until the transaction ends.</summary>
    Task<bool> LockPendingCreatorAsync(string reference, CancellationToken token);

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

    /// <summary>Puts the command in the workflow's inbox.</summary>
    Task EnqueueAsync(OperatorRow row, CancellationToken token);
}

/// <summary>What a committed checkpoint says about the commands that fit it. A parked workflow has no terminal mark until it ends.</summary>
/// <param name="Header">The checkpoint's header, which a retention policy needs, or null when it was not read.</param>
internal sealed record OperatorTarget(InstanceStatus Status, bool Suspended, FoundationTerminalStamp? Terminal, FoundationParkMark? Park,
    bool Clearing, string? Header);

/// <summary>A retention policy as it stands when a cleanup is admitted.</summary>
internal interface IRetentionDecision
{
    long Revision { get; }

    /// <summary>Whether the policy covers this kind of workflow and its time to be kept has passed.</summary>
    bool Allows(string? header, InstanceStatus status, long endedAt);
}

/// <summary>The inbox row of an operator command. A <paramref name="Due"/> of zero is due at once.</summary>
internal sealed record OperatorRow(string Id, int Partition, string Target, string Kind, string Header, long Due, long KeepUntil, string? ReplyTo);
