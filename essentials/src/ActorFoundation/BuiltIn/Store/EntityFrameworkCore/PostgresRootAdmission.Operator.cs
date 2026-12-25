using Kernel.Foundation.Hosting;
using Kernel.Durable;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    /// <summary>Admits an operator command, or returns null when its caller stopped waiting first.</summary>
    internal Task<Contract.Admission?> OperateAsync(OperatorCommandRequest command, CancellationToken token) =>
        new OperatorAdmission(new OperatorStore(create, wake), deduplicationWindow, pressure).AdmitAsync(command, token);

    // Only the host's own retention worker asks this. It has no operation id: the admission derives one from the workflow's end.
    internal async ValueTask<Contract.Admission> AdmitRetentionDeleteAsync(Contract.BoundScope scope, Contract.ActorRef actor,
        string selection, CancellationToken token) =>
        (await OperateAsync(new(scope.Tenant, actor.Id, "", Kinds.Delete, selection) { ByRetention = true }, token))!;

    private sealed class OperatorStore(Func<KernelDb> create, OwnerWake? wake) : IOperatorStore
    {
        public async Task<T> RunAsync<T>(Func<IOperatorTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token)
        {
            await using var db = create();
            // Read Committed: a statement that follows a lock sees what the previous holder committed.
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
            await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
            var result = await work(new OperatorTransaction(db), token);
            await transaction.CommitAsync(token);
            wake?.Send(db.InboxWrites);
            return result;
        }
    }

    private sealed class OperatorTransaction(KernelDb db) : IOperatorTransaction
    {
        private readonly RootAdmissionStatements _statements = RootAdmissionStatements.For(db);

        public Task<long> ReadClockAsync(CancellationToken token) => _statements.ReadClockAsync(db, token);

        public Task<FoundationReadCursor> ReadSelectionCursorAsync(CancellationToken token) => ReadCursorAsync(db, token);

        public async Task<IRetentionDecision> ReadRetentionAsync(string tenant, CancellationToken token) =>
            await EfStore.ReadRetentionAdmissionPolicyAsync(db, tenant, now: null, token);

        public Task<CreationAddress?> FindRootAsync(string tenant, string reference, bool exclusive, CancellationToken token) => exclusive
            ? _statements.LockRootAddressAsync(db, tenant, reference, token)
            : RootAddressAsync(db, tenant, reference, token);

        public async Task<OperatorTarget?> LockTargetAsync(CreationAddress root, string tenant, string reference, bool withHeader,
            CancellationToken token) => (await _statements.LockOperatorTargetAsync(db, root, tenant, reference, withHeader, token))?.Read();

        public Task<bool> LockPendingCreatorAsync(string reference, CancellationToken token) =>
            _statements.LockPendingCreatorAsync(db, reference, token);

        public Task<string?> ReadReceiptAsync(string tenant, string digest, bool liveOnly, CancellationToken token) =>
            _statements.ReadOperatorReceiptAsync(db, tenant, digest, liveOnly, token);

        public async Task<string?> ReadFailedDeliveryAsync(string tenant, string reference, FoundationParkMark park, CancellationToken token) =>
            (await EfStore.ReadFailedParkDeliveryAsync(db, tenant, reference, park, token))?.Proof;

        public Task<bool> HasHeldCallersAsync(CreationAddress root, int limit, CancellationToken token) =>
            _statements.IsAtHeldReplyLimitAsync(db, root, limit, token);

        public Task<long?> TryWriteReceiptAsync(string tenant, string digest, string reference, long windowMs, CancellationToken token) =>
            _statements.ClaimOperatorReceiptAsync(db, tenant, digest, reference, windowMs, token);

        public async Task EnqueueAsync(OperatorRow row, CancellationToken token)
        {
            await _statements.EnqueueOperatorAsync(db, row, token);
            db.InboxWrites.Add(row.Partition);
        }
    }

    // A candidate read. A subsequent owner must recheck the command and checkpoint at its fence before applying it.
    internal async Task<Message?> ReadDueRootOperatorAsync(string tenant, string reference, CancellationToken token)
    {
        await using var db = create();
        await using var pinned = await EfStore.BeginPinnedRootOperationAsync(db, token);
        if (pinned is null) await EfStore.RequireStoreVersionsAsync(db, token);
        var row = await RootAdmissionStatements.For(db).ReadDueOperatorAsync(db, tenant, reference, token);
        return row is null ? null : OperatorRows.Decode(row, reference);
    }

    internal async Task<InstanceStatus?> ReadOperatorTimeoutStatusAsync(string tenant, string reference, CancellationToken token)
    {
        await using var db = create();
        await using var pinned = await EfStore.BeginPinnedRootOperationAsync(db, token);
        return await RootAdmissionStatements.For(db).ReadRootStatusAsync(db, tenant, reference, token);
    }
}
