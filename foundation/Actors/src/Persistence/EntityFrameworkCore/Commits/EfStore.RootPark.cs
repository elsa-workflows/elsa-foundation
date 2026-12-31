namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    private PreparedRoot PreparePark(WorkerRoot root, TurnCommit turn, ParkActor park, PartitionFence fence)
    {
        if (turn.Row is not { Fault: { } fault } row) throw new RootShapeRefusal();
        var parent = turn.FoundationRootChildSends is { } sends ? PrepareRootChildEffects(root, row, sends) ?? throw new RootShapeRefusal() : null;
        if (parent is not (null or { Starts.Length: 0, Inputs.Length: 0, Notice: not null })) throw new RootShapeRefusal();
        if (turn.Expected is not { } expected) return PrepareParkedStart(root, turn, park, fence, parent);
        if (!park.Inputs.All(input => CanKeep(root, row, input))) throw new RootShapeRefusal();
        return new(turn.Journal is null ? null : new(root.Actor, null, null, [], [], [], [], [], turn.Journal),
            new RootPark(root, expected, park, DurableKeyJson.Write(fault), parent, RootSelfIssuer));
    }

    /// <summary>The park of an actor whose first turn failed: the actor is written parked, and it keeps the message that started it.</summary>
    private PreparedRoot PrepareParkedStart(WorkerRoot root, TurnCommit turn, ParkActor park, PartitionFence fence, RootChildEffects? parent)
    {
        var start = park.Inputs[0];
        var prepared = PrepareFirstRoot(root, start, fence, turn.Row!, turn.Journal!);
        return WithRootChildEffects(prepared with { Checkpoint = (FirstRootCheckpoint)prepared.Checkpoint with { KeptStart = EncodeFailedStart(root, start) } },
            parent, turn.Row!.Parent);
    }

    private Message EncodeFailedStart(WorkerRoot root, Message start)
    {
        var issuer = RootSelfIssuer ?? throw new RootShapeRefusal();
        return SelfRows.Encode(issuer, root.Actor, 1, FailedStart.Ordinal, FailedStart.Create(issuer, start));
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
