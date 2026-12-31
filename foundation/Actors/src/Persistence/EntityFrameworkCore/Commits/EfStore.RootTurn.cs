
namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    /// <summary>A later turn of a workflow, as its owner decided it.</summary>
    /// <param name="Row">The workflow as the turn leaves it.</param>
    /// <param name="CommandsOnly">Whether the workflow took nothing but commands when it took <paramref name="Inputs"/>.</param>
    /// <param name="Recalls">The timers that the turn withdraws.</param>
    internal sealed record RootTurnCheckpoint(WorkerRoot Root, InstanceRow Row, string State, string Header, byte[]? Wire, long Growth,
        IReadOnlyList<Message> Inputs, bool CommandsOnly, string[] Recalls, FoundationSelfIssuer? Issuer) : QualifiedRootCheckpoint(Row.Revision)
    {
        internal RootChildEffects? ChildEffects { get; init; }
        internal TurnContributions? Contributions { get; init; }

        /// <summary>The attempt whose result the turn took from memory. The job still has its ticket and its assignment.</summary>
        internal WorkerJobGrant? EndsJob { get; init; }

        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken cancellationToken) =>
            RootTurnWriter.TrySaveAsync(db, [this], cancellationToken);
    }

    internal static Message DecodeRootInput(ActorDb db, MessageEntity row, string reference, FoundationSelfIssuer? issue, bool timed = false) =>
        row.InboxScope switch
        {
            RootTimedJobScope => timed ? DecodeRootTimedRow(row) : throw RootShape(),
            RootSelfScope => DecodeRootSelf(row, issue),
            InboxKey.OccurrenceScope when IsStoredRootChildNotice(row.Start) =>
                DecodeRootChildNotice(row, reference),
            InboxKey.OccurrenceScope when IsStoredRootChildInput(row.Start) =>
                DecodeRootChildInput(row, reference),
            InboxKey.OccurrenceScope when row.Start == RootChildCascadeWire =>
                DecodeChildCascadeControl(row, reference),
            _ => OperatorEnvelope.IsOccurrence(new(row.Id, row.InboxScope))
                ? OperatorRows.Decode(row, reference)
                : DirectRows.Decode(db, row, reference)
        };
}
