namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal static bool RecordsConsumedRootJob(KernelDb db) => db.UsesRootComposedParkRecovery && db.UsesRootTimedJobSettlement;

    internal static FormattableString WithParkJobResult(KernelDb db, FormattableString update, string? consumedId) =>
        RecordsConsumedRootJob(db) && consumedId is not null
            ? RootLiveJobStatements.For(db).WithParkJobResult(update, consumedId)
            : update;

    internal static FormattableString WithLiveParkJob(KernelDb db, FormattableString update, string? proof) =>
        RecordsConsumedRootJob(db) && proof is not null
            ? RootLiveJobStatements.For(db).WithLiveParkJob(update, proof)
            : update;

    internal static FormattableString ClearParkJobPins(KernelDb db, FormattableString update, bool recovered) =>
        RecordsConsumedRootJob(db) && recovered
            ? RootLiveJobStatements.For(db).ClearParkJobPins(update)
            : update;

    internal static FormattableString SelectParkJobPins(KernelDb db, FormattableString query) =>
        RootLiveJobStatements.For(db).SelectParkJobPins(query, RecordsConsumedRootJob(db));

    private static async Task<string?> ReadConsumedRootJobAsync(KernelDb db, string actor, int partition, string? registry,
        CancellationToken token)
    {
        if (!RecordsConsumedRootJob(db) || JobRegistry.Read(registry) is not [var job]) return null;
        var id = StoredJobId(InboxKey.JobResult(actor, job.Key, 1, job.Generation));
        return await RootLiveJobStatements.For(db).ReadConsumedAsync(db, id, actor, partition, job.Generation, token);
    }

    internal static async Task<bool> ClearConsumedRootJobAsync(KernelDb db, string actor, int partition, string? consumedId,
        CancellationToken token) =>
        consumedId is null || await RootLiveJobStatements.For(db).ClearConsumedAsync(db, consumedId, actor, partition, token) == 1;
}
