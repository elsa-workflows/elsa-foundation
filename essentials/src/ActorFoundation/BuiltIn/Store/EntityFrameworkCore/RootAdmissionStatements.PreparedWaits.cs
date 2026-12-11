namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>Lets the rest of the current transaction read and write rows without row-level security policies.</summary>
    internal abstract Task BypassRowSecurityAsync(KernelDb db, CancellationToken token);

    /// <summary>Locks the tables a prepared wait delivery reads, except its receipts, for the rest of the current transaction.</summary>
    internal abstract Task LockPreparedWaitSourcesAsync(KernelDb db, CancellationToken token);

    /// <summary>Locks the prepared wait receipts for the rest of the current transaction.</summary>
    internal abstract Task LockPreparedWaitReceiptsAsync(KernelDb db, CancellationToken token);

    /// <summary>Checks that the prepared wait receipts belong to the installed root source.</summary>
    internal abstract Task CheckPreparedWaitReceiptsAsync(KernelDb db, CancellationToken token);

    /// <summary>Whether <paramref name="error"/> says a relation is missing or is not a table.</summary>
    internal abstract bool IsMissingRelation(Exception error);

    /// <summary>Binds a prepared wait delivery statement to the pinned <paramref name="pin"/>.</summary>
    internal abstract FormattableString BindPreparedWaitSource(FormattableString query, RootSource pin);
}
