using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    /// <summary>Keeps the outputs of a workflow that the checkpoint before this one ended.</summary>
    internal sealed record RootTerminalOutputCheckpoint(WorkerRoot Root, long Revision, TerminalOutput Output)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            await using var engine = EngineDialect.For(db).Open(db);
            engine.Add(new TerminalOutputEntity
            {
                Tenant = Root.Tenant, Reference = Root.Reference, Revision = Revision, CapturedAt = db.FencedAt, Names = Output.Names, Output = Output.Value
            });
            await engine.SaveChangesAsync(token);
            return true;
        }
    }
}
