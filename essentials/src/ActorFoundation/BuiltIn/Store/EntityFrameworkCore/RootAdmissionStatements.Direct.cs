namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>The database clock in Unix milliseconds.</summary>
    internal abstract Task<long> ReadClockAsync(KernelDb db, CancellationToken token);

    /// <summary>
    /// The actor and creation a root reference names, or null. With <paramref name="guarded"/>, read under the store's format
    /// lock.
    /// </summary>
    internal abstract Task<CreationAddress?> ReadRootAddressAsync(KernelDb db, string tenant, string reference, bool guarded,
        CancellationToken token);

    /// <summary>
    /// The status of the root's live checkpoint, locked shared until the transaction ends, or null when it has none.
    /// </summary>
    internal abstract Task<InstanceStatus?> LockRootStatusAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        CancellationToken token);

    /// <summary>
    /// Whether the root's creator is still pending, with no checkpoint yet. Locks that creator shared until the transaction ends.
    /// </summary>
    internal abstract Task<bool> LockPendingCreatorAsync(KernelDb db, string reference, CancellationToken token);

    /// <summary>Whether the root's live checkpoint is parked, so it takes inputs although Faulted.</summary>
    internal abstract Task<bool> IsParkedAsync(KernelDb db, CreationAddress address, string tenant, string reference, CancellationToken token);

    /// <summary>
    /// Whether the root's checkpoint ended in <paramref name="status"/> under <paramref name="stateFamily"/>, with its terminal mark
    /// at its current revision.
    /// </summary>
    internal abstract Task<bool> IsQualifiedTerminalAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        InstanceStatus status, string stateFamily, CancellationToken token);

    /// <summary>Whether a live receipt holds this input operation for the root.</summary>
    internal abstract Task<bool> HasDirectReceiptAsync(KernelDb db, string reference, string digest, CancellationToken token);

    /// <summary>
    /// Claims the receipt of an input operation for <paramref name="windowMs"/>. Returns when the receipt expires, or null when a
    /// live receipt already holds the operation.
    /// </summary>
    internal abstract Task<long?> ClaimDirectReceiptAsync(KernelDb db, string reference, string digest, long windowMs,
        CancellationToken token);

    /// <summary>The root's pending outside inputs in arrival order, without event waits and operator commands.</summary>
    internal abstract Task<List<MessageEntity>> ReadPendingDirectAsync(KernelDb db, string tenant, string reference,
        CancellationToken token);

    /// <summary>Deletes the input receipts whose window has passed. Returns how many it deleted.</summary>
    internal abstract Task<int> SweepDirectReceiptsAsync(KernelDb db, CancellationToken token);

    /// <summary>
    /// Serialises the admissions of one caller key until the transaction ends. <paramref name="key"/> names the tenant and the
    /// key's digest.
    /// </summary>
    internal abstract Task LockCallerKeyAsync(KernelDb db, string key, CancellationToken token);
}
