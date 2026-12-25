using System.Data;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.PostgresRootAdmissionStatements;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal async Task<PreparedWaitReceipt> DeliverPreparedWaitsAsync(Contract.BoundScope scope, string operation, string sourceDigest,
        IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew, CancellationToken token)
    {
        if (scope.IsHostIsolated) throw new ArgumentException("A prepared external wait source requires an ordinary tenant.", nameof(scope));
        var selected = RootEventAdmission.SnapshotPreparedWaitDeliveries(operation, sourceDigest, deliveries);
        for (var retry = 0; ; retry++)
        {
            try { return await DeliverAsync(); }
            catch (PostgresException error) when (retry < 2 &&
                error.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10 * (retry + 1)), token);
            }
        }

        async Task<PreparedWaitReceipt> DeliverAsync()
        {
            using var attempt = pressure?.Begin(scope.Tenant, RootAdmissionKind.Input);
            await using var db = create();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
            var operationLock = scope.Tenant + "\u001fprepared-waits:" + operation;
            await RootAdmissionStatements.For(db).LockKeysAsync(db,
                [operationLock, .. selected.Select(delivery => scope.Tenant + "_" + delivery.Key)], token);
            var now = await RootAdmissionStatements.For(db).ReadClockAsync(db, token);
            var receipt = await RootEventAdmission.DeliverPreparedWaitsAsync(db, scope.Tenant, operation, sourceDigest,
                selected, allowNew, now, deduplicationWindow, attempt, token);
            await CommitAsync(db, transaction, token);
            attempt?.Committed();
            return receipt;
        }
    }
}
