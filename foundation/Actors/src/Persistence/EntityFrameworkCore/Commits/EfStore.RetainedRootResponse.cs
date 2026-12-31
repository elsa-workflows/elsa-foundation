namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    /// <summary>Keeps the response of a workflow with the checkpoint before this one. A workflow keeps its first response.</summary>
    private sealed record RetainedRootResponseCheckpoint(string Reference, RetainedRootResponse Response) : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token)
        {
            await using var engine = EngineDialect.For(db).Open(db);
            return await db.RetainResponseAsync(engine, Reference, Response.Key, Response.CapturedAt, Response.Present, Response.Payload, token);
        }
    }
}
