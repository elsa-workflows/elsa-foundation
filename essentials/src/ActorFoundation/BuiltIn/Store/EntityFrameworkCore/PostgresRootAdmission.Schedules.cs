using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal static async Task BindScheduleOwnerAsync(KernelDb db, string? auxiliaryActor, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        await RootScheduleOwnerMode.BindAsync(db, auxiliaryActor, token);
        await transaction.CommitAsync(token);
    }
}
