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

    // The rows locked for settlement are exactly the expected inputs, in order and envelope for envelope.
    internal static bool MatchesSettledInputs(KernelDb db, List<MessageEntity> rows, string reference, CreationAddress actor,
        IReadOnlyList<InboxKey> expected, Message[]? expectedEnvelopes, FoundationSelfIssuer? issue) =>
        MatchesSettledInputs(db, rows, reference, actor, expected, expectedEnvelopes, issue, out _);

    private static bool MatchesSettledInputs(KernelDb db, List<MessageEntity> rows, string reference, CreationAddress actor,
        IReadOnlyList<InboxKey> expected, Message[]? expectedEnvelopes, FoundationSelfIssuer? issue, out Message[] messages)
    {
        messages = [];
        if (issue is null && rows.Any(row => row.InboxScope == RootSelfScope))
            return false;
        messages = rows.Select(row => DecodeRootInput(db, row, reference, issue)).ToArray();
        var decoded = messages;
        return SameInputs(decoded, expected) && !decoded.Any(m => m.TargetCreation != actor.Creation) &&
            (expectedEnvelopes is null || decoded.SequenceEqual(expectedEnvelopes));
    }

    // Settles the first due inputs of a parked root, or of one that an operator ends without a turn.
    internal static async Task<bool> SettleRootInputsAsync(KernelDb db, string reference, CreationAddress actor, IReadOnlyList<InboxKey> expected,
        Message[]? expectedEnvelopes, FoundationSelfIssuer? issue, bool suspended, CancellationToken cancellationToken,
        bool includePrivateInputs = true, bool parked = false) =>
        await RootCheckpointStatements.For(db).SettleRootInputsAsync(db, reference, actor, expected, expectedEnvelopes, issue, suspended,
            cancellationToken, includePrivateInputs, parked);

    // The PostgreSQL settlement. Its statements are PostgresRootCheckpointStatements members.
    internal static async Task<bool> SettlePostgresRootInputsAsync(KernelDb db, string reference, CreationAddress actor,
        IReadOnlyList<InboxKey> expected, Message[]? expectedEnvelopes, FoundationSelfIssuer? issue, bool suspended,
        CancellationToken cancellationToken, bool includePrivateInputs, bool parked)
    {
        var home = new InstanceRef(actor.Id).Partition;
        var rows = await PostgresRootCheckpointStatements.LockSettledInputsAsync(db, reference, actor, home, expected, suspended,
            includePrivateInputs, parked, cancellationToken);
        if (!MatchesSettledInputs(db, rows, reference, actor, expected, expectedEnvelopes, issue, out var messages)) return false;

        var consumed = expected.Where(k => k.Scope == -1).Select(k => k.Id).ToArray();
        if (consumed.Length > 0 && await PostgresRootCheckpointStatements.DeleteSettledSelfRowsAsync(db, consumed, actor, home,
            cancellationToken) != consumed.Length) return false;
        var notices = messages.Where(message => message.FoundationRootChildNotice || message.FoundationRootChildInput || message.Kind == Kinds.Cascade).Select(message => message.InboxKey.Id).ToArray();
        if (notices.Length > 0 && await PostgresRootCheckpointStatements.DeleteSettledNoticesAsync(db, notices, actor, home,
            cancellationToken) != notices.Length) return false;
        var ids = expected.Where(k => k.Scope == InboxKey.FoundationOccurrenceScope && !notices.Contains(k.Id)).Select(k => k.Id).ToArray();
        if (ids.Length == 0) return true;
        var settled = await PostgresRootCheckpointStatements.SettleOccurrencesAsync(db, ids, actor, home, cancellationToken);
        return settled == ids.Length;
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
