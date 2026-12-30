namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    private PreparedRoot? PrepareRootParkRecover(WorkerRoot root, TurnCommit turn, RecoverParkedActor recover)
    {
        if (turn.Journal is null || !recover.Covers(turn)) throw RootShape();
        // The owner read the actor and what it keeps at different moments. The decision only holds when both had the same revision.
        if (turn.Expected != recover.Revision) return null;
        return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal), new RootParkRecover(root, recover, RootSelfIssuer));
    }

    /// <summary>Resumes a parked workflow.</summary>
    internal sealed record RootParkRecover(WorkerRoot Root, RecoverParkedActor Decision, FoundationSelfIssuer? SelfIssuer)
        : QualifiedRootCheckpoint(checked(Decision.Revision + 1))
    {
        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token) => RecoveryWriter.TrySaveAsync(db, this, token);
    }
}
