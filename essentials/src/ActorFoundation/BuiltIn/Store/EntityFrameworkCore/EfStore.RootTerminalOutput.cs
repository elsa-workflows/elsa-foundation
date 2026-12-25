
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
}
