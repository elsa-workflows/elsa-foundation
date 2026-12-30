namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    private PreparedRoot PrepareRootPark(WorkerRoot root, TurnCommit turn, ParkActor park)
    {
        if (!park.Covers(turn) || turn.Row is not { Fault: { } fault } row || !park.Inputs.All(input => CanKeep(root, row, input))) throw RootShape();
        var parent = turn.FoundationRootChildSends is { } sends ? PrepareRootChildEffects(root, row, sends) ?? throw RootShape() : null;
        if (parent is not (null or { Starts.Length: 0, Inputs.Length: 0, Notice: not null })) throw RootShape();
        return new(turn.Journal is null ? null : new(root.Actor, null, null, [], [], [], [], [], turn.Journal),
            new RootPark(root, turn.Expected!.Value, park, DurableKeyJson.Write(fault), parent, RootSelfIssuer));
    }

    // The inbox looks for any other message among those that the workflow sent to itself, and would report a lost commit when it is not there.
    private bool CanKeep(WorkerRoot root, InstanceRow row, Message input) => root.Owns(input.InboxKey) &&
        (input.InboxKey.Scope == InboxKey.OccurrenceScope || RootSelfIssuer is not null && FoundationSelfSend.IsSelfInput(input, root.Actor, 1) ||
            RootJobTicket.IsRecordedResult(input, row));

    /// <summary>Parks a workflow, or lets a parked one keep more messages.</summary>
    internal sealed record RootPark(WorkerRoot Root, long Expected, ParkActor Decision, string EncodedFault, RootChildEffects? ChildEffects,
        FoundationSelfIssuer? SelfIssuer) : QualifiedRootCheckpoint(checked(Expected + 1))
    {
        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token) => ParkWriter.TrySaveAsync(db, this, token);
    }
}
