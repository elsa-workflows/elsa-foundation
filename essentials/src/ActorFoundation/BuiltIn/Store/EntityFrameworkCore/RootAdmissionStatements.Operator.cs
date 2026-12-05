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
    /// Whether <paramref name="error"/> says a relation or schema of a selected root source no longer resolves, so the source
    /// is unreadable as selected.
    /// </summary>
    internal abstract bool IsUnavailableSource(Exception error);

    /// <summary>Whether <paramref name="error"/> is a failure of this engine's database provider.</summary>
    internal abstract bool IsProviderFailure(Exception error);

    /// <summary>
    /// The actor and creation a root reference names, locked so held operator admissions for one birth run one at a time,
    /// or null.
    /// </summary>
    internal abstract Task<CreationAddress?> LockRootAddressAsync(KernelDb db, string tenant, string reference, CancellationToken token);

    /// <summary>
    /// The root an operator operation's receipt names, or null. With <paramref name="liveOnly"/>, only a receipt still in its
    /// window. <paramref name="marker"/>, when set, is the store marker the retention policy was read from: the read sees
    /// nothing if the store has moved since.
    /// </summary>
    internal abstract Task<string?> ReadOperatorReceiptAsync(KernelDb db, string tenant, string digest, long? marker, bool liveOnly,
        CancellationToken token);

    /// <summary>Whether the root already holds <paramref name="limit"/> pending operator commands with held callers.</summary>
    internal abstract Task<bool> IsAtHeldReplyLimitAsync(KernelDb db, CreationAddress address, int limit, CancellationToken token);

    /// <summary>
    /// Claims the receipt of an operator operation for <paramref name="windowMs"/>. Returns when the receipt expires, or null when a
    /// live receipt holds the operation or the store moved from <paramref name="marker"/>.
    /// </summary>
    internal abstract Task<long?> ClaimOperatorReceiptAsync(KernelDb db, string tenant, string digest, string reference, long windowMs,
        long? marker, CancellationToken token);

    /// <summary>
    /// Inserts the command's occurrence row unless the store moved from <paramref name="marker"/>. Returns the number of rows
    /// inserted.
    /// </summary>
    internal abstract Task<int> EnqueueOperatorAsync(KernelDb db, RootOperatorRow row, long? marker, CancellationToken token);

    /// <summary>
    /// The ended checkpoint a Delete selection names, locked shared until the transaction ends, or null. With
    /// <paramref name="marker"/>, also its header, and only if the store has not moved from it.
    /// </summary>
    internal abstract Task<EfStore.RetentionAdmissionTarget?> LockDeleteSelectionAsync(KernelDb db, CreationAddress address,
        string tenant, string reference, FoundationTerminalStamp mark, long? marker, CancellationToken token);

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

    /// <summary>Deletes the operator receipts whose window has passed. Returns how many it deleted.</summary>
    internal abstract Task<int> SweepOperatorReceiptsAsync(KernelDb db, CancellationToken token);
}
