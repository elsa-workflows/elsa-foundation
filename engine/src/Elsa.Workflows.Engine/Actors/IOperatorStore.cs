using Elsa.Actors.Addressing;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// Commands that an operator sends to one workflow. <see cref="OperatorAdmission"/> holds the rules; a store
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

    /// <summary>The workflow that the operation's receipt names while it lives, or null.</summary>
    Task<string?> ReadReceiptAsync(string tenant, string digest, CancellationToken token);

    /// <summary>Proof of the one delivery that parked the workflow at <paramref name="park"/>, or null when there is no such delivery.</summary>
    Task<string?> ReadFailedDeliveryAsync(string tenant, string reference, FoundationParkMark park, CancellationToken token);

    /// <summary>Whether at least <paramref name="limit"/> commands of the workflow wait with a caller on the line.</summary>
    Task<bool> HasHeldCallersAsync(CreationAddress root, int limit, CancellationToken token);

    /// <summary>
    /// Adds a receipt that lives for <paramref name="windowMs"/> to the command that is enqueued next, and returns when it ends. Null when a
    /// live receipt already holds the operation.
    /// </summary>
    Task<long?> TryAddReceiptAsync(string tenant, string digest, string reference, long windowMs, CancellationToken token);
}
