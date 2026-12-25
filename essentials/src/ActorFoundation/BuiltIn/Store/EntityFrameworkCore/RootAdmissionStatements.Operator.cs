using Kernel.Foundation.Hosting;

namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>
    /// The actor and creation a root reference names, locked so held operator admissions for one birth run one at a time,
    /// or null.
    /// </summary>
    internal abstract Task<CreationAddress?> LockRootAddressAsync(KernelDb db, string tenant, string reference, CancellationToken token);

    /// <summary>
    /// The root an operator operation's receipt names, or null. With <paramref name="liveOnly"/>, only a receipt still in its
    /// window.
    /// </summary>
    internal abstract Task<string?> ReadOperatorReceiptAsync(KernelDb db, string tenant, string digest, bool liveOnly,
        CancellationToken token);

    /// <summary>Whether the root already holds <paramref name="limit"/> pending operator commands with held callers.</summary>
    internal abstract Task<bool> IsAtHeldReplyLimitAsync(KernelDb db, CreationAddress address, int limit, CancellationToken token);

    /// <summary>
    /// Claims the receipt of an operator operation for <paramref name="windowMs"/>. Returns when the receipt expires, or null when a
    /// live receipt holds the operation.
    /// </summary>
    internal abstract Task<long?> ClaimOperatorReceiptAsync(KernelDb db, string tenant, string digest, string reference, long windowMs, CancellationToken token);

    /// <summary>
    /// Inserts the command's occurrence row. Returns the number of rows inserted.
    /// </summary>
    internal abstract Task<int> EnqueueOperatorAsync(KernelDb db, OperatorRow row, CancellationToken token);

    /// <summary>
    /// What the root's checkpoint says about the commands that fit it, locked shared until the transaction ends, or null when it has no
    /// checkpoint or is retired. With <paramref name="withHeader"/>, also its header.
    /// </summary>
    internal abstract Task<OperatorTargetRow?> LockOperatorTargetAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        bool withHeader, CancellationToken token);

    /// <summary>The root's first pending operator command that has fallen due, or null.</summary>
    internal abstract Task<MessageEntity?> ReadDueOperatorAsync(KernelDb db, string tenant, string reference, CancellationToken token);

    /// <summary>The status of the root's checkpoint, or null when it has none.</summary>
    internal abstract Task<InstanceStatus?> ReadRootStatusAsync(KernelDb db, string tenant, string reference, CancellationToken token);
}
