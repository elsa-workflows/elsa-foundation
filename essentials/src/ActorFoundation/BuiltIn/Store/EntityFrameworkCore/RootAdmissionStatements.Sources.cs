namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>Locks the event start tables for the rest of the current transaction.</summary>
    internal abstract Task LockEventStartSourcesAsync(KernelDb db, CancellationToken token);

    /// <summary>Locks the public event tables, with this profile's host, dispatch and bridge tables, for the rest of the current transaction.</summary>
    internal abstract Task LockPublicEventStartSourcesAsync(KernelDb db, CancellationToken token);

    /// <summary>Binds an event start statement to the pinned <paramref name="pin"/>.</summary>
    internal abstract FormattableString BindEventStartSource(KernelDb db, FormattableString sql, RootSource pin);

    /// <summary>Binds a public event statement to the pinned <paramref name="pin"/>.</summary>
    internal abstract FormattableString BindPublicEventStartSource(KernelDb db, FormattableString sql, RootSource pin);

    /// <summary>Binds a live event statement to the pinned <paramref name="pin"/>, or to no source check when it is null.</summary>
    internal abstract FormattableString BindEventSource(FormattableString sql, RootSource? pin);

    /// <summary>Binds a caller-key admission statement to the pinned <paramref name="pin"/>.</summary>
    internal abstract FormattableString BindKeyedSource(FormattableString sql, RootSource pin);

    /// <summary>Whether <paramref name="error"/> rolled back a whole attempt that may be retried as it was: a deadlock or a serialization failure.</summary>
    internal abstract bool IsRetryableConflict(Exception error);
}
