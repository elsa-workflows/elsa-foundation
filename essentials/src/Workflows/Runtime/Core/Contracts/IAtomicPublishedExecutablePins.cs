using System.Data.Common;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

// The transaction reads and locks the current rows at these coordinates before validating the stamped start.
internal sealed record AtomicPublishedExecutableAuthority(string DefinitionId, string SlotName, string SourceReferenceId,
    Func<WorkflowActivationSlot, WorkflowExecutableSourceReference, bool> Matches);

// A PostgreSQL Runtime store can admit the prepared root on its own physical transaction.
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
