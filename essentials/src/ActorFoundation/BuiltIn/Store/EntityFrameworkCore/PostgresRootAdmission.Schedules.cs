using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmissionStatements;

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

    /// <summary>Schedules in a PostgreSQL store.</summary>
    internal sealed class ScheduleStore(Func<KernelDb> create, OwnerWake? wake = null) : IRootScheduleStore
    {
        public Task<T> ReadAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, CancellationToken token) =>
            WriteAsync(work, token);

        // Read Committed: a statement that follows a lock sees what the previous holder committed.
        public async Task<T> WriteAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, CancellationToken token)
        {
            await using var db = create();
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
            var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, token);
            var result = await work(new ScheduleTransaction(db, issuer), token);
            await transaction.CommitAsync(token);
            wake?.Send(db.InboxWrites);
            return result;
        }
    }

    private sealed class ScheduleTransaction(KernelDb db, RootIssuer issuer) : EfScheduleTransaction(db)
    {
        public override Task<RootIssuer> ReadIssuerAsync(CancellationToken token) => Task.FromResult(issuer);

        public override async Task<bool> TryCreateRootAsync(string tenant, ScheduleRootKey key, string scheduleActorType, RootCreation root,
            CancellationToken token) =>
            Claimed(await InsertScheduleRootAsync(Database, tenant, key, scheduleActorType, root, token));

        public override async Task<bool> TryCreateWorkflowAsync(string tenant, RootCreation workflow, CancellationToken token)
        {
            if (!Claimed(await InsertScheduledWorkflowAsync(Database, tenant, workflow, token))) return false;
            Database.InboxWrites.Add(workflow.Creator.Target.Partition);
            return true;
        }

        // The first Stop has no row to lock. This serializes both first writers and later updates.
        public override Task LockControlAsync(string tenant, string key, CancellationToken token) =>
            LockScheduleControlAsync(Database, DurableKeyJson.Write(new[] { "schedule-control", tenant, key }), token);

        public override async Task EnqueueControlAsync(StoredScheduleRoot root, ScheduleControlMessage message, TimeSpan keepFor,
            CancellationToken token)
        {
            if (await InsertScheduleControlMessageAsync(Database, root, message, keepFor, token) != 1)
                throw new StoreFormatException("The schedule control could not enqueue to its exact schedule root.");
        }

        private static bool Claimed(RootStartWrite write)
        {
            if (write is { Claimed: true, Enqueued: false }) throw new StoreFormatException("A schedule write has no complete birth and first message.");
            return write.Claimed;
        }
    }
}
