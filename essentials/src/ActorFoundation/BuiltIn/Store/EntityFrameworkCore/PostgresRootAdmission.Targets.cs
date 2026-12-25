using System.Data;
using Kernel.Durable;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    /// <summary>
    /// Runs the work in one transaction, commits it, and then tells the owners of the inboxes it wrote. The work locks the store's
    /// format first. At Read Committed a statement that follows a lock sees what the previous holder committed.
    /// </summary>
    private static async Task<T> RunAsync<T>(Func<KernelDb> create, OwnerWake? wake, Func<KernelDb, CancellationToken, Task<T>> work,
        CancellationToken token)
    {
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var result = await work(db, token);
        await transaction.CommitAsync(token);
        wake?.Send(db.InboxWrites);
        return result;
    }

    private abstract class TargetTransaction(KernelDb db) : IRootTargetTransaction
    {
        private protected KernelDb Database => db;
        private protected RootAdmissionStatements Statements { get; } = RootAdmissionStatements.For(db);

        public Task<long> ReadClockAsync(CancellationToken token) => Statements.ReadClockAsync(db, token);

        public Task<CreationAddress?> FindRootAsync(string tenant, string reference, bool exclusive, CancellationToken token) => exclusive
            ? Statements.LockRootAddressAsync(db, tenant, reference, token)
            : Statements.ReadRootAddressAsync(db, tenant, reference, token);

        public async Task<RootTarget?> LockTargetAsync(CreationAddress root, string tenant, string reference, bool withHeader,
            CancellationToken token) => (await Statements.LockTargetAsync(db, root, tenant, reference, withHeader, token))?.Read();

        public Task<bool> LockPendingCreatorAsync(string reference, CancellationToken token) =>
            Statements.LockPendingCreatorAsync(db, reference, token);

        public async Task EnqueueAsync(InboxRow row, CancellationToken token)
        {
            await Statements.EnqueueAsync(db, row, token);
            db.InboxWrites.Add(row.Partition);
        }
    }
}
