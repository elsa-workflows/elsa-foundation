using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    /// <summary>Keeps the response of a workflow with the checkpoint before this one. A workflow keeps its first response.</summary>
    private sealed record RetainedRootResponseCheckpoint(string Reference, RetainedRootResponse Response) : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            await using var engine = EngineDialect.For(db).Open(db);
            var kept = await engine.Set<RootResponseEntity>().Where(row => row.Reference == Reference).Select(row => row.ResponseKey).SingleOrDefaultAsync(token);
            if (kept is not null) return kept == Response.Key;
            engine.Add(new RootResponseEntity
            {
                Reference = Reference, ResponseKey = Response.Key, CapturedAt = Response.CapturedAt, Present = Response.Present, Payload = Response.Payload
            });
            await engine.SaveChangesAsync(token);
            return true;
        }
    }

    internal static async Task<PreparedRootResponse?> ReadRetainedRootResponseAsync(ActorFoundationDbContext engine, PreparedRootStart birth, string responseKey,
        CancellationToken token) =>
        await PreparedStarts.IsBornAsync(engine, birth, token)
            ? await engine.Set<RootResponseEntity>().Where(row => row.Reference == birth.Reference && row.ResponseKey == responseKey)
                .Select(row => new PreparedRootResponse(row.CapturedAt, row.Present, row.Payload)).SingleOrDefaultAsync(token)
            : null;
}
