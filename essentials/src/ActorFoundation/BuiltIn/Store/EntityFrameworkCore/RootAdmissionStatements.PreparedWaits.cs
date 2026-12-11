namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>Lets the rest of the current transaction read and write rows without row-level security policies.</summary>
    internal abstract Task BypassRowSecurityAsync(KernelDb db, CancellationToken token);

    /// <summary>
    /// Locks the tables a prepared wait delivery reads for the rest of the current transaction, and checks that the prepared wait
    /// receipts belong to the installed root source.
    /// </summary>
    internal abstract Task LockPreparedWaitSourcesAsync(KernelDb db, CancellationToken token);

    /// <summary>Binds a prepared wait delivery statement to the pinned <paramref name="pin"/>.</summary>
    internal abstract FormattableString BindPreparedWaitSource(FormattableString query, RootSource pin);
}
