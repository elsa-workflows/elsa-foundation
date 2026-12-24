using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record RootTerminalOutputCheckpoint(WorkerRoot Root, long Revision, TerminalOutput Output)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            // The preceding checkpoint must have advanced this root's committed history in this fenced transaction.
            return await RootCheckpointStatements.For(db).InsertTerminalOutputAsync(db, Root, Revision, Output, token) == 1;
        }
    }

    internal async Task<Contract.ActorTerminalOutput?> ReadRootTerminalOutputAsync(string tenant, string reference,
        long endedAt, bool includeValues, CancellationToken token)
    {
        await using var db = create();
        if (!postgres)
            return await ReadSqliteRootSnapshotAsync(db, _ => ReadAsync(), token);

        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        return await ReadAsync();

        Task<Contract.ActorTerminalOutput?> ReadAsync() =>
            RootCheckpointStatements.For(db).ReadTerminalOutputAsync(db, tenant, reference, endedAt, includeValues, token);
    }

}
