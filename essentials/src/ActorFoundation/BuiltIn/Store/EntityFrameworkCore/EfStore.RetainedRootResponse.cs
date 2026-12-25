using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Response = Kernel.Foundation.Hosting.PreparedRootResponse;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private sealed record RetainedRootResponseCheckpoint(WorkerRoot Root, long Revision, RetainedRootResponse Response, bool Retired = false)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            // The same fenced transaction must have already written this actor checkpoint.
            if (!await RootCheckpointStatements.For(db).HasCheckpointedBirthAsync(db, Root, Revision, Retired, token))
                return false;

            var inserted = await RootCheckpointStatements.For(db).InsertRetainedResponseAsync(db, Root.Reference, Response, token);
            return inserted == 1 || await RootCheckpointStatements.For(db).HasRetainedResponseAsync(db, Root.Reference, Response.Key, token);
        }
    }

    internal static async Task<Response?> ReadRetainedRootResponseAsync(KernelDb db, PreparedRootStart birth, string responseKey,
        CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null)
            return null;
        await using var engine = EngineDialect.For(db).Open(db);
        if (!await PreparedStarts.IsBornAsync(engine, birth, token)) return null;
        return await RootCheckpointStatements.For(db).ReadRetainedResponseAsync(db, birth.Reference, responseKey, token);
    }
}
