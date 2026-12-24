using System.Runtime.CompilerServices;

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
        FormattableStringFactory.Create(query.Format.Replace("/*park-job-result*/",
                RecordsConsumedRootJob(db) ? """i."FoundationParkJobResult" """ : "CAST(NULL AS text)", StringComparison.Ordinal)
            .Replace("/*park-live-job*/", RecordsConsumedRootJob(db) ? """i."FoundationParkLiveJob" """ : "CAST(NULL AS text)",
                StringComparison.Ordinal), query.GetArguments());

    private static async Task<bool> KeepsConsumedRootJobAsync(KernelDb db, string actor, int partition, string registry,
        string consumedId, CancellationToken token) =>
        RecordsConsumedRootJob(db) && JobRegistry.Read(registry).FindAll(job => JobResultId(actor, job) == consumedId) is [var job] &&
        await RootLiveJobStatements.For(db).ReadConsumedAsync(db, consumedId, actor, partition, job.Generation, token) is not null;

    internal static async Task<bool> ClearConsumedRootJobAsync(KernelDb db, string actor, int partition, string? consumedId,
        CancellationToken token) =>
        consumedId is null || await RootLiveJobStatements.For(db).ClearConsumedAsync(db, consumedId, actor, partition, token) == 1;
}
