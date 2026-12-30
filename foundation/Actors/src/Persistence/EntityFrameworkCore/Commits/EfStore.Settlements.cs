namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    private PreparedRoot PrepareSettlement(WorkerRoot root, TurnCommit turn, SettlementCommand command)
    {
        if (!command.Covers(turn) || !turn.Done.Concat(turn.Consumed).All(root.Owns)) throw RootShape();
        return new(null, command switch
        {
            SettleWithoutTurn settle => PrepareLateMessages(root, turn, settle),
            RefuseInput refuse => new RefusedRootInput(root, refuse.Refused),
            SaveParkedJobResult save => new ParkedTimedJobCheckpoint(root, save.Result),
            _ => throw RootShape()
        });
    }

    private TerminalRootInputs PrepareLateMessages(WorkerRoot root, TurnCommit turn, SettleWithoutTurn settle)
    {
        // A job that was running when its workflow ended finishes where nothing waits for it: its ticket and deadline left with
        // the end, so there is no message of it to settle.
        var jobs = turn.Consumed.Where(IsRootJobInput).Select(StoredJobId).ToArray();
        return new(root, [.. turn.Done, .. turn.Consumed.Where(key => !IsRootJobInput(key))], RootSelfIssuer, WithoutParkFacts(settle.Operator), jobs,
            _rootChildReference, _rootChildMessageHandle);
    }

    /// <summary>The messages that an ended workflow still receives. <paramref name="SettledJobs"/> ended with it.</summary>
    internal sealed record TerminalRootInputs(WorkerRoot Root, IReadOnlyList<InboxKey> Keys, FoundationSelfIssuer? Issue,
        Message? HeldOperator, string[] SettledJobs, Func<string, CreationAddress, string>? ChildReference,
        Func<string, string>? ChildHandle) : QualifiedRootCheckpoint(0)
    {
        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken cancellationToken) =>
            EndedWorkflowWriter.TrySaveAsync(db, this, cancellationToken);
    }
}
