using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private async Task<IReadOnlyList<InstanceRow>> LoadPostgresWorkerRootsAsync(KernelDb db, WorkerRoots scope,
        IReadOnlyCollection<string> ids, CancellationToken token)
    {
        var actors = ids.Distinct(StringComparer.Ordinal).ToArray();
        if (actors.Length == 0) return [];
        // The load is this transaction's only statement. It takes the actors as an array and seeks each birth and
        // checkpoint by key.
        await using var pinned = await BeginPinnedRootOperationAsync(db, token, genericPlans: true);
        return await LoadPinnedPostgresWorkerRootsAsync(db, scope, actors, token);
    }

    internal async Task<IReadOnlyList<InstanceRow>> LoadPinnedPostgresWorkerRootsAsync(KernelDb db, WorkerRoots scope,
        string[] actors, CancellationToken token)
    {
        var rows = await RootWorkerStatements.For(db).LoadRootsAsync(db, scope.FixedPartition, actors, token);
        return MaterializeWorkerRoots(scope, rows);
    }
}
