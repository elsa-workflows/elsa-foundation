using System.Diagnostics.CodeAnalysis;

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
            EndParkedActor end => new RootParkEnd(root, end, PrepareEndedRelatives(root, turn), RootSelfIssuer),
            DeleteActor delete => new RootRetirement(root, delete),
            _ => throw RootShape()
        });
    }

    // The polled envelope carries the Park facts read with it; the stored row does not.
    [return: NotNullIfNotNull(nameof(message))]
    internal static Message? WithoutParkFacts(Message? message) => message?.Operator is { RootParkFacts: not null } command
        ? message with { Operator = command with { RootParkFacts = null } } : message;

    // What the end of a workflow sends to its parent, its children and its jobs.
    private RootChildEffects? PrepareEndedRelatives(WorkerRoot root, TurnCommit turn)
    {
        if (turn is not { Row: { } row, FoundationRootChildSends: { } sends }) return null;
        var effects = PrepareRootChildEffects(root, row, sends) ?? throw RootShape();
        if (turn.FoundationCascade?.Entries is not { } entries) return effects;
        return entries.Jobs.IsEmpty ? WithChildCascadePages(root, row, entries, effects) : WithPagedRootJobs(root, row, entries, effects);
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

    /// <summary>Deletes a workflow. Its deletion takes <paramref name="Position"/> in the journal.</summary>
    internal sealed record RootRetirement(WorkerRoot Root, DeleteActor Decision, long Position = 0) : QualifiedRootCheckpoint(-1)
    {
        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token) => DeletionWriter.TrySaveAsync(db, this, token);
    }

    /// <summary>Clears what a parked workflow keeps, and ends the workflow when that is all of it.</summary>
    internal sealed record RootParkEnd(WorkerRoot Root, EndParkedActor Decision, RootChildEffects? ChildEffects, FoundationSelfIssuer? SelfIssuer)
        : QualifiedRootCheckpoint(checked(Decision.Revision + 1))
    {
        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token) => ParkEndWriter.TrySaveAsync(db, this, token);
    }
}
