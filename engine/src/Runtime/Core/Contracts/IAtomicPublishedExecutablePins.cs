using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

// The transaction reads and locks the current rows at these coordinates before validating the stamped start.
internal sealed record AtomicPublishedExecutableAuthority(string DefinitionId, string SlotName, string SourceReferenceId,
    Func<WorkflowActivationSlot, WorkflowExecutableSourceReference, bool> Matches);

// The open transaction of a Runtime store, as an opaque handle: only a storage provider looks inside.
internal sealed record RuntimeStoreTransaction(object ProviderTransaction);

// A Runtime store whose database the engine store can share admits the prepared root on its own physical
// transaction (#6350).
// The pins identify the admission: two calls with the same pins are attempts of the same admission, with the same write.
// A pin row does not record which write it committed with, so the pins of one actor and issuance must only ever be
// written through this contract, never also through the unshared pin methods.
// - True: the pins and the write are committed. When the pins already existed, an earlier attempt committed them with
//   its write, and admit is not called again, also when the publication was replaced in between.
// - False: nothing of this call is visible. admit returned false, canCommit returned false, a pin was released, or the
//   publication no longer matches.
// - An exception: the store first tries to read the pins back and answers true (present) or false (released) when
//   it can. Only when the pins are absent or unreadable does the exception surface, and the outcome is then unknown.
internal interface IAtomicPublishedExecutablePins
{
    bool CanShareTransaction(string connectionString);

    /// <summary>The Runtime store's connection string when an engine store on <paramref name="provider"/> can share its transactions, otherwise
    /// null. An engine configured without a connection string of its own shares this one (#6350).</summary>
    string? SharedConnectionString(string provider);

    bool HasPhysicalPublicationAuthority(IWorkflowActivationAuthority slots, IWorkflowExecutableSourceReferenceStore sources);

    ValueTask<bool> TryPinAndAdmitAsync(IReadOnlyCollection<RuntimeExecutablePin> pins, WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source, Func<RuntimeStoreTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit,
        CancellationToken budget, CancellationToken caller);

    ValueTask<bool> TryPinAndAdmitAsync(IReadOnlyCollection<RuntimeExecutablePin> pins, AtomicPublishedExecutableAuthority authority,
        Func<RuntimeStoreTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit,
        CancellationToken budget, CancellationToken caller);

    // The starts of several publications admitted in one transaction (the owners' group commit, #6350). Every publication
    // must have an open protection row, so no pin is written: the transaction share-locks each publication's slot and
    // source, then each protection row, in one fixed order, and calls admit. A write conflict is retried in a new
    // transaction within the budget, which calls admit again.
    // - True: the write is committed.
    // - False: nothing of this call is visible. A publication no longer matches, a protection row is not open, or admit
    //   or canCommit returned false. The caller then admits the starts on their own.
    // - An exception: before COMMIT nothing is visible; at or after COMMIT the outcome is unknown, and nothing here can
    //   settle it, because no pin is left to read back.
    ValueTask<bool> TryAdmitProtectedAsync(
        IReadOnlyList<(IReadOnlyCollection<RuntimeExecutablePin> Pins, AtomicPublishedExecutableAuthority Authority)> publications,
        Func<RuntimeStoreTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit, CancellationToken budget, CancellationToken caller);
}
