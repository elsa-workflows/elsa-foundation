using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private void RequireQualifiedRootWriter()
    {
        using var db = create();
        if (Engine is null && postgres && OwnedCommit) return;
        if (Engine is not null || !(db.Database.IsSqlite() || postgres) || !OwnedCommit)
            throw new NotSupportedException("Qualified checkpoints require PostgreSQL or the owned SQLite root writer.");
    }

    internal WorkerRoots BindSqliteWorkerNode(Func<Contract.ActorHeader, bool>? withholds = null)
    {
        using var db = create();
        if (!db.Database.IsSqlite() || postgres || Engine is not null || !OwnedSetsAvailable)
            throw new NotSupportedException("A SQLite root node requires the shipped context and owned commits.");
        // Ended roots settle their physical FIFO without a model, including actors that withhold by header alone.
        return InstallWorkerScope(new(null, [], discover: true) { AuthoredWithholds = withholds, SettlesEndedMailbox = true });
    }
}
