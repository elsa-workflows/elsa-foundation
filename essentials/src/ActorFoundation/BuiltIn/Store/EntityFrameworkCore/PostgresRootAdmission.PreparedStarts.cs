using System.Data;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    private ProtectedRootAdmission ProtectedStarts => new(new StartStore(create), deduplicationWindow, pressure);

    internal Task<Contract.Admission?> AdmitProtectedRootStartAsync(string tenant, string operation, StartSpec spec,
        ProtectRootStartAsync protectRootStart, CancellationToken token, CancellationToken caller) =>
        ProtectedStarts.AdmitAsync(new(tenant, operation, spec), protectRootStart, token, caller, WakeOwner);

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
            var result = await work(new StartTransaction(db, issuer), token);
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(caller);
            return result;
        }
    }

    private sealed class StartTransaction(KernelDb db, RootIssuer issuer) : EfProtectedStartTransaction(db)
    {
        private readonly RootAdmissionStatements _admission = RootAdmissionStatements.For(db);

        public override Task<RootIssuer> ReadIssuerAsync(CancellationToken token) => Task.FromResult(issuer);

        public override Task<long> ReadClockAsync(CancellationToken token) => _admission.ReadClockAsync(Database, token);

        public override Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token) =>
            _admission.ReadStartReceiptAsync(Database, tenant, operationDigest, liveOnly: true, token);

        public override async Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor,
            CancellationToken token)
        {
            var (header, payload) = root.Encode();
            var write = await _admission.WriteStartAsync(Database, new(tenant, operationDigest, root.Reference,
                (long)keepFor.TotalMilliseconds, root.Creator, root.Fingerprint, header, payload, root.Creator.ReplyTo), token);
            if (!write.Claimed)
                return await _admission.ReadStartReceiptAsync(Database, tenant, operationDigest, liveOnly: false, token)
                    ?? throw new InvalidOperationException("The conflicting root receipt no longer exists.");
            if (!write.Enqueued) throw new InvalidOperationException("A protected root start must commit its creator with the receipt.");
            return null;
        }
    }
}
