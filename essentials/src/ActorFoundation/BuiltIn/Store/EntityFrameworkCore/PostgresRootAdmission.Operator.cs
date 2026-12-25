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
        public Task<T> RunAsync<T>(Func<IOperatorTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken token) =>
            PostgresRootAdmission.RunAsync(create, wake, async (db, ct) =>
            {
                await RootAdmissionStatements.For(db).LockFormatAsync(db, ct);
                return await work(new OperatorTransaction(db), ct);
            }, token);
    }

    private sealed class OperatorTransaction(KernelDb db) : TargetTransaction(db), IOperatorTransaction
    {
        public Task<FoundationReadCursor> ReadSelectionCursorAsync(CancellationToken token) => ReadCursorAsync(Database, token);

        public async Task<IRetentionDecision> ReadRetentionAsync(string tenant, CancellationToken token) =>
            await EfStore.ReadRetentionAdmissionPolicyAsync(Database, tenant, now: null, token);

        public Task<string?> ReadReceiptAsync(string tenant, string digest, bool liveOnly, CancellationToken token) =>
            Statements.ReadOperatorReceiptAsync(Database, tenant, digest, liveOnly, token);

        public async Task<string?> ReadFailedDeliveryAsync(string tenant, string reference, FoundationParkMark park, CancellationToken token) =>
            (await EfStore.ReadFailedParkDeliveryAsync(Database, tenant, reference, park, token))?.Proof;

        public Task<bool> HasHeldCallersAsync(CreationAddress root, int limit, CancellationToken token) =>
            Statements.IsAtHeldReplyLimitAsync(Database, root, limit, token);

        public Task<long?> TryWriteReceiptAsync(string tenant, string digest, string reference, long windowMs, CancellationToken token) =>
            Statements.ClaimOperatorReceiptAsync(Database, tenant, digest, reference, windowMs, token);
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
