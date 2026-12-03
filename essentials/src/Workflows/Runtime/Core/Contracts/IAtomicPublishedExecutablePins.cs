using System.Data.Common;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

// The transaction reads and locks the current rows at these coordinates before validating the stamped start.
internal sealed record AtomicPublishedExecutableAuthority(string DefinitionId, string SlotName, string SourceReferenceId,
    Func<WorkflowActivationSlot, WorkflowExecutableSourceReference, bool> Matches);

// A PostgreSQL Runtime store can admit the prepared root on its own physical transaction.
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

    /// <summary>The Runtime store's PostgreSQL connection string, or null on another provider. A PostgreSQL kernel configured
    /// without a connection string of its own shares this one (#6350).</summary>
    string? PostgresConnectionString { get; }

    bool HasPhysicalPublicationAuthority(IWorkflowActivationAuthority slots, IWorkflowExecutableSourceReferenceStore sources);

    ValueTask<bool> TryPinAndAdmitAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source, Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit,
        CancellationToken budget, CancellationToken caller);

    ValueTask<bool> TryPinAndAdmitAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, AtomicPublishedExecutableAuthority authority,
        Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit,
        CancellationToken budget, CancellationToken caller);
}
