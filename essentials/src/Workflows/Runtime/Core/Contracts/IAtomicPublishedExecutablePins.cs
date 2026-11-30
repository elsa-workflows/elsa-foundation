using System.Data.Common;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

// The transaction reads and locks the current rows at these coordinates before validating the stamped start.
internal sealed record AtomicPublishedExecutableAuthority(string DefinitionId, string SlotName, string SourceReferenceId,
    Func<WorkflowActivationSlot, WorkflowExecutableSourceReference, bool> Matches);

// A PostgreSQL Runtime store can admit the prepared root on its own physical transaction.
// The pins identify the admission: two calls with the same pins are attempts of the same admission, with the same write.
// - True: the pins and the write are committed. When the pins already existed, an earlier attempt committed them with
//   its write, and admit is not called again, also when the publication was replaced in between.
// - False: nothing of this call is visible. admit returned false, canCommit returned false, a pin was released, or the
//   publication no longer matches.
// - An exception leaves the outcome unknown unless the pins can be read back.
internal interface IAtomicPublishedExecutablePins
{
    bool CanShareTransaction(string connectionString);

    bool HasPhysicalPublicationAuthority(IWorkflowActivationAuthority slots, IWorkflowExecutableSourceReferenceStore sources);

    ValueTask<bool> TryPinAndAdmitAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source, Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit,
        CancellationToken budget, CancellationToken caller);

    ValueTask<bool> TryPinAndAdmitAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, AtomicPublishedExecutableAuthority authority,
        Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit,
        CancellationToken budget, CancellationToken caller);
}
