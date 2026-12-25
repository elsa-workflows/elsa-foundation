using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record RootTurnCheckpoint(string Tenant, string Reference, RootImage Current, InstanceStatus Status,
        string State, string Header, byte[]? Wire, long Growth, int StateVersion, Message[] Inputs, FoundationSelfIssuer? Issue, string[]? Recalls,
        bool? OperatorSuspension, RootJobState? JobState, RootJobCompletion? JobCompletion, bool TimedJob,
        bool WithheldInputs = false)
        : QualifiedRootCheckpoint(checked(Current.Revision + 1))
    {
        internal RootChildEffects? ChildEffects { get; init; }

        /// <summary>The registry of background jobs that the turn leaves.</summary>
        internal string? Jobs => JobState is null ? Current.Jobs : JobState.Jobs;

        internal override Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken cancellationToken) =>
            RootTurnWriter.TrySaveAsync(db, this, cancellationToken);
    }

    internal static Message DecodeRootInput(KernelDb db, MessageEntity row, string reference, FoundationSelfIssuer? issue, bool timed = false) =>
        row.InboxScope switch
        {
            RootTimedJobScope => timed ? DecodeRootTimedRow(row) : throw RootShape(),
            RootSelfScope => DecodeRootSelf(row, issue),
            InboxKey.FoundationOccurrenceScope when IsStoredRootChildNotice(row.Start) =>
                DecodeRootChildNotice(row, reference, sqlite: db.Database.IsSqlite()),
            InboxKey.FoundationOccurrenceScope when IsStoredRootChildInput(row.Start) =>
                DecodeRootChildInput(row, reference),
            InboxKey.FoundationOccurrenceScope when row.Start == RootChildCascadeWire =>
                DecodeChildCascadeControl(row, reference),
            _ => OperatorEnvelope.IsOccurrence(new(row.Id, row.InboxScope))
                ? OperatorRows.Decode(row, reference)
                : PostgresRootAdmission.DecodeDirect(row, reference, true, true, true,
                    authoredEvents: true, publicEvents: true, keyedStarts: true)
        };

    private PreparedRoot PrepareRootTurn(string tenant, string reference, RootImage current,
        IReadOnlyList<Message> inputs, PartitionFence fence, InstanceStatus status, string? state, int stateVersion,
        string typeData, IReadOnlyDictionary<string, string> labels, string? journal, string[]? recalls = null, bool? operatorSuspension = null,
        RootJobState? jobState = null, RootJobCompletion? jobCompletion = null, bool timedJob = false,
        bool operatorTermination = false, long terminalGrowth = 0, bool withheldInputs = false)
    {
        RequireQualifiedRootWriter();
        if (current is not { Revision: >= 1, Status: InstanceStatus.Running, Actor.Creation: 1 } ||
            new InstanceRef(current.Actor.Id).Partition != fence.Partition ||
            // An operator's command has one outcome: a Terminate ends the root Cancelled, a Suspend or Resume leaves it Running.
            operatorTermination && status != InstanceStatus.Cancelled ||
            operatorSuspension is not null && status != InstanceStatus.Running)
            throw new ArgumentException("Invalid running root or target disposition.", nameof(current));
        if (status != InstanceStatus.Running && journal is null)
            throw new ArgumentException("A terminal public root requires its journal entry.", nameof(journal));
        var accepted = inputs.ToArray();
        if (accepted.Length == 0 || accepted.Any(message => !QualifiedInput(message) ||
            message.InboxKey.Match is not null || message.Target.Id != current.Actor.Id || message.TargetCreation != current.Actor.Creation) ||
            accepted.Select(message => message.InboxKey).Distinct().Count() != accepted.Length ||
            operatorSuspension is null && !operatorTermination && accepted.Any(message => message.Operator is not null) ||
            operatorTermination && accepted is not [{ Kind: Kinds.Terminate, Operator: not null }])
            throw new ArgumentException("The turn requires distinct qualified inputs for its exact actor creation.", nameof(inputs));
        var (stored, header) = EncodeRootContent(current.Model, current.Definition, state is not null ? StableBodyMarker : null, stateVersion, typeData, labels, journal);
        var wire = state is not null ? RootSelfContent.Encode(state) : null;
        var image = new InstanceRow(current.Actor.Id, "", "", status, "null", checked(current.Revision + 1), null)
            .WithFoundationState(stored);
        var root = new RootTurnCheckpoint(tenant, reference, current, status, StoredState.Encode(image),
            header, wire, terminalGrowth, stateVersion, accepted, RootSelfIssuer, recalls, operatorSuspension, jobState, jobCompletion, timedJob,
            withheldInputs);
        var turn = new TurnCommit(image.Id, null, null, [], [], [], [], [], journal);
        return new(turn, root);

        bool QualifiedInput(Message message) => timedJob || message.InboxKey.Scope == InboxKey.FoundationOccurrenceScope ||
            RootSelfIssuer is { } issue && FoundationSelfSend.IsSelfInput(message, current.Actor.Id, current.Actor.Creation);
    }
}
