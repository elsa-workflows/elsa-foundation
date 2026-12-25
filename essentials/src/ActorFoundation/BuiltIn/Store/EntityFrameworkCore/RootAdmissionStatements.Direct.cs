namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>The database clock in Unix milliseconds.</summary>
    internal abstract Task<long> ReadClockAsync(KernelDb db, CancellationToken token);

    /// <summary>The actor and creation a root reference names, or null.</summary>
    internal abstract Task<CreationAddress?> ReadRootAddressAsync(KernelDb db, string tenant, string reference, CancellationToken token);

    /// <summary>
    /// Whether the root's creator is still pending, with no checkpoint yet. Locks that creator shared until the transaction ends.
    /// </summary>
    internal abstract Task<bool> LockPendingCreatorAsync(KernelDb db, string reference, CancellationToken token);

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

    /// <summary>
    /// Serialises the admissions of one caller key until the transaction ends. <paramref name="key"/> names the tenant and the
    /// key's digest.
    /// </summary>
    internal abstract Task LockCallerKeyAsync(KernelDb db, string key, CancellationToken token);
}
