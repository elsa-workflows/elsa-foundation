namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    private PreparedRoot? PrepareOperatorDecision(WorkerRoot root, TurnCommit turn, OperatorDecision decision)
    {
        if (!decision.Covers(turn)) throw RootShape();
        // The owner read the actor and what it keeps at different moments. The decision only holds when both had the same revision.
        if (turn.Expected != decision.Revision) return null;
        return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal), decision switch
        {
            RecoverParkedActor recover => new RootParkRecover(root, recover, RootSelfIssuer),
            RefuseOperatorCommand refuse => new OperatorCommandRefusal(root, refuse, RootSelfIssuer),
            _ => throw RootShape()
        });
    }

    /// <summary>Resumes a parked workflow.</summary>
    internal sealed record RootParkRecover(WorkerRoot Root, RecoverParkedActor Decision, FoundationSelfIssuer? SelfIssuer)
        : QualifiedRootCheckpoint(checked(Decision.Revision + 1))
    {
        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token) => RecoveryWriter.TrySaveAsync(db, this, token);
    }

    /// <summary>Refuses a command on a parked workflow, or one that names a park which a recovery has ended since.</summary>
    internal sealed record OperatorCommandRefusal(WorkerRoot Root, RefuseOperatorCommand Decision, FoundationSelfIssuer? SelfIssuer)
        : QualifiedRootCheckpoint(checked(Decision.Revision + 1))
    {
        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token) => CommandRefusalWriter.TrySaveAsync(db, this, token);
    }
}
