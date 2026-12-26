using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    private void RequireQualifiedRootWriter()
    {
        using var db = create();
        if (!OwnedCommit || !(postgres || db.Database.IsSqlite()))
            throw new NotSupportedException("The store of a host writes its commits itself.");
    }

    internal OwnerBinding BindSqliteWorkerNode(Func<Contract.ActorHeader, bool>? withholds = null)
    {
        using var db = create();
        if (!db.Database.IsSqlite() || postgres || !OwnedSetsAvailable)
            throw new NotSupportedException("A SQLite root node requires the shipped context and owned commits.");
        // Ended roots settle their physical FIFO without a model, including actors that withhold by header alone.
        return BindOwner(withholds, settlesEndedMailbox: true);
    }
}
