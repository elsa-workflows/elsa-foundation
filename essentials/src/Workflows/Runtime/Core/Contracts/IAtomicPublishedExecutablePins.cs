using System.Data.Common;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

// A PostgreSQL Runtime store can admit the prepared root on its own physical transaction.
internal interface IAtomicPublishedExecutablePins
{
    bool CanShareTransaction(string connectionString);

    ValueTask<bool> TryPinAndAdmitAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source, Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit,
        CancellationToken budget, CancellationToken caller);
}
