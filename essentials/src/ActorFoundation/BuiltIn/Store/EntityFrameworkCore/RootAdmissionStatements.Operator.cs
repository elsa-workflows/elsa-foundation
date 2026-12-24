namespace Kernel.EntityFramework;

/// <summary>
/// One operator command's occurrence row: its inbox key and target, its kind and header, when it falls due, how long its
/// receipt keeps it, and the held caller's reply route.
/// </summary>
internal sealed record RootOperatorRow(string Id, int Partition, string Target, string Kind, string Header, long Due, long KeepUntil,
    string? ReplyTo);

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
    /// Inserts the command's occurrence row. Returns the number of rows
    /// inserted.
    /// </summary>
    internal abstract Task<int> EnqueueOperatorAsync(KernelDb db, RootOperatorRow row, CancellationToken token);

    /// <summary>
    /// The ended checkpoint a Delete selection names, locked shared until the transaction ends, or null. With
    /// <paramref name="readHeader"/>, also its header.
    /// </summary>
    internal abstract Task<EfStore.RetentionAdmissionTarget?> LockDeleteSelectionAsync(KernelDb db, CreationAddress address,
        string tenant, string reference, FoundationTerminalStamp mark, bool readHeader, CancellationToken token);

    /// <summary>
    /// Whether the root's checkpoint is parked at exactly <paramref name="mark"/> (and not suspended, when
    /// <paramref name="requireUnsuspended"/> is set). Locks it shared until the transaction ends.
    /// </summary>
    internal abstract Task<bool> LockParkSelectionAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        FoundationParkMark mark, bool requireUnsuspended, CancellationToken token);

    /// <summary>Whether the root's Park is being cleared.</summary>
    internal abstract Task<bool> IsClearingParkAsync(KernelDb db, CreationAddress address, CancellationToken token);

    /// <summary>Whether the root's checkpoint is parked at any mark. Locks it shared until the transaction ends.</summary>
    internal abstract Task<bool> LockParkedRootAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        CancellationToken token);

    /// <summary>The root's first pending operator command that has fallen due, or null.</summary>
    internal abstract Task<MessageEntity?> ReadDueOperatorAsync(KernelDb db, string tenant, string reference, CancellationToken token);

    /// <summary>The status of the root's checkpoint, or null when it has none.</summary>
    internal abstract Task<InstanceStatus?> ReadRootStatusAsync(KernelDb db, string tenant, string reference, CancellationToken token);
}
