using System.Data;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    private ProtectedRootAdmission ProtectedStarts => new(new StartStore(create), deduplicationWindow, pressure);

    private void WakeOwner(InstanceRef created) => wake?.Send([created.Partition]);

    /// <summary>Protected starts in a PostgreSQL store.</summary>
    internal sealed class StartStore(Func<KernelDb> create) : IProtectedStartStore
    {
        public Task<T> ReadAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
            WriteAsync(work, token, token);

        // Read Committed: a statement that follows a lock sees what the previous holder committed.
        public Task<T> WriteAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, CancellationToken token,
            CancellationToken caller) => RunAsync(work, IsolationLevel.ReadCommitted, token, caller);

        public async Task<T> ProveAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, bool writing, CancellationToken token)
        {
            try { return await RunAsync(work, IsolationLevel.RepeatableRead, token, token); }
            catch (NpgsqlException error) when (error.IsTransient && !token.IsCancellationRequested)
            {
                throw new TimeoutException("PostgreSQL could not prove a prepared start.", error);
            }
        }

        private async Task<T> RunAsync<T>(Func<IProtectedStartTransaction, CancellationToken, Task<T>> work, IsolationLevel isolation,
            CancellationToken token, CancellationToken caller)
        {
            await using var db = create();
            await using var transaction = await db.Database.BeginTransactionAsync(isolation, token);
            var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, token);
            var result = await work(new StartTransaction(db, new RootStartTransaction(db, issuer)), token);
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(caller);
            return result;
        }
    }

    private sealed class StartTransaction(KernelDb db, IRootStartTransaction births) : EfProtectedStartTransaction(db, births);
}
