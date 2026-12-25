using Kernel.Foundation.Hosting;

namespace Kernel.EntityFramework;

/// <summary>
/// The schedule reads and controls that every database has in common. A database adds its locks and inserts.
/// </summary>
internal abstract class EfScheduleTransaction(KernelDb db) : IRootScheduleTransaction
{
    private protected KernelDb Database => db;

    public Task RequireOwnerAsync(string scheduleActorType, CancellationToken token) =>
        RootScheduleOwnerMode.RequireAsync(db, scheduleActorType, token);

    public abstract Task<RootIssuer> ReadIssuerAsync(CancellationToken token);

    public Task<StoredScheduleRoot?> FindRootAsync(string tenant, string key, CancellationToken token) =>
        RootScheduleStatements.FindRootAsync(db, tenant, key, token);

    public abstract Task<bool> TryCreateRootAsync(string tenant, ScheduleRootKey key, string scheduleActorType, RootCreation root,
        CancellationToken token);

    public Task<StoredWorkflowBirth?> FindBirthAsync(string reference, bool confirmRetirement, CancellationToken token) =>
        RootScheduleStatements.ReadOccurrenceBirthAsync(db, reference, confirmRetirement, token);

    public abstract Task<bool> TryCreateWorkflowAsync(string tenant, RootCreation workflow, CancellationToken token);

    public abstract Task LockControlAsync(string tenant, string key, CancellationToken token);

    public Task<ScheduleControlMark?> ReadControlAsync(string tenant, string key, CancellationToken token) =>
        RootScheduleStatements.ReadControlAsync(db, tenant, key, token);

    public async Task<bool> TryWriteControlAsync(ScheduleControlMark next, ScheduleControlMark? prior, CancellationToken token) =>
        (prior is null
            ? await RootScheduleStatements.InsertControlAsync(db, next, token)
            : await RootScheduleStatements.AdvanceControlAsync(db, next, prior, token)) == 1;

    public abstract Task EnqueueControlAsync(StoredScheduleRoot root, ScheduleControlMessage message, TimeSpan keepFor, CancellationToken token);
}
