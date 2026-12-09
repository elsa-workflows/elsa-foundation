using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal static long ParkStorageScope(Message input) => input.FoundationJobResult ? RootTimedJobScope :
        input.InboxKey.Scope == InboxKey.FoundationOccurrenceScope ? InboxKey.FoundationOccurrenceScope : RootSelfScope;

    internal static string ParkStorageId(Message input) => input.FoundationJobResult ? StoredJobId(input.InboxKey) : input.InboxKey.Id;

    // The fenced Park path keeps direct or qualified private inputs and can open on an authenticated timed-job result.
    private async Task<PreparedRoot?> PrepareRootParkOpeningAsync(WorkerRoot root, TurnCommit turn, bool parkedOperators,
        CancellationToken cancellationToken)
    {
        var opening = turn.OpensPark;
        RootPublicationPark? publication = null;
        if (turn.FoundationPublicationSequence is { } sequence)
        {
            if (!opening || _ordinaryRoots?.PagesPublicEvents != true || turn.Row is not { } author ||
                turn.FoundationCatchUpFailed is not { } failure || failure.Limit <= 0 || failure.Attempts < failure.Limit || sequence <= 0 ||
                turn.FoundationRootParkInputs is not [var expectedInput] || expectedInput.FoundationPublish is not { Authored: { } work } issued ||
                work.Tenant != root.Tenant || !issued.Owns(author, expectedInput) || expectedInput.InboxKey != failure.Key ||
                failure.Key.Scope != RootPublicEventTicket.Scope || turn.Done is not [var done] || done != failure.Key ||
                turn.FoundationKept is not { Count: 1 } retained || !retained.TryGetValue(failure.Key, out var keptReason) ||
                keptReason != ParkKeepReason.Consumed)
                throw RootShape();
            publication = new(expectedInput, sequence, failure.Attempts);
            turn = turn with
            {
                Done = [], FoundationKept = new Dictionary<InboxKey, ParkKeepReason>(), FoundationRootParkInputs = [],
                FoundationPublicationSequence = null, FoundationCatchUpFailed = null
            };
        }
        var retry = _ordinaryRoots?.RecoversInlineInitialRoots == true && RootSelfIssuer is { } inlineIssuer &&
            turn.Row is { } initial && turn.FoundationRootParkInputs is [var retryInput] && FoundationInlineRetry.Matches(inlineIssuer, initial, retryInput);
        var reason = turn.Journal is null || retry ? ParkKeepReason.Arrived : ParkKeepReason.Consumed;
        var repark = !opening && reason == ParkKeepReason.Consumed;
        // S5a: a composed Park set opens the Park without the operator command whose own turn failed. The command keeps its
        // row and FIFO place, unmarked, so the owner polls it again on the parked root.
        var split = parkedOperators && opening && turn.Done.Any(PostgresRootAdmission.IsOperatorOccurrence);
        string[] returned = split ? turn.Done.Where(PostgresRootAdmission.IsOperatorOccurrence).Select(key => key.Id).ToArray() : [];
        if (split) turn = WithoutOperators(turn);
        // A recorded timed result is already durably published. If its actor callback faults,
        // keep that exact result beside the same job registration in the Park commit.
        var recorded = opening && RootTimedJobSettlementEnabled && turn.Row is { } resultTarget &&
            turn.FoundationRootParkInputs is [var result] && RootJobTicket.IsRecordedResult(result, resultTarget);
        // A Park keeps the row's Suspended flag, as the in-memory reference does. Only a composed set with operators can
        // suspend a root, so only there can a Park open or continue on a suspended one.
        if (turn.Row is not { Status: InstanceStatus.Faulted, Fault: { } fault } row || row.Suspended && !parkedOperators ||
            turn.Expected is not > 0 || opening && !retry && reason != ParkKeepReason.Consumed || turn.Done.Count == 0 && !split && publication is null ||
            turn.FoundationKept is not { } kept || kept.Count != turn.Done.Count ||
            turn.FoundationRootParkInputs is not { } envelopes || !SameInputs(envelopes, turn.Done) ||
            (!recorded && envelopes.Any(input => input.InboxKey.Scope != InboxKey.FoundationOccurrenceScope &&
                (_ordinaryRoots?.KeepsPrivateParkInputs != true || RootSelfIssuer is null ||
                    !FoundationSelfSend.IsSelfInput(input, root.Actor, 1)))) ||
            turn.Done.Any(key => !root.Owns(key) ||
                PostgresRootAdmission.IsOperatorOccurrence(key) || !kept.TryGetValue(key, out var actual) ||
                actual != reason) || turn.Done.Distinct().Count() != kept.Count ||
            turn.Consumed.Count != 0 || turn.Sent.Count != 0 || turn.Subscribed.Count != 0 ||
            turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 } ||
            turn != new TurnCommit(root.Actor, row, turn.Expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed,
                turn.Unsubscribed, turn.Journal, Unsubscribe: opening || repark, Held: turn.Held)
                { OpensPark = opening, FoundationKept = kept, FoundationRootParkInputs = envelopes,
                    FoundationRootChildSends = turn.FoundationRootChildSends } ||
            row.FoundationDispatchHeader is not { } header)
            throw RootShape();

        var current = await ReadFirstRootAsync(root.Tenant, root.Reference, cancellationToken);
        var priorStatus = opening ? InstanceStatus.Running : InstanceStatus.Faulted;
        if (current?.Revision != turn.Expected || current.Status != priorStatus || current.Suspended != row.Suspended) return null;
        var expected = WorkerRow(root, current) with
        {
            Status = InstanceStatus.Faulted, Revision = checked(current.Revision + 1), Fault = opening ? fault : current.Fault,
            FoundationDispatchHeader = header
        };
        if (row != expected || header.Tenant != root.Tenant || header.Reference != root.Reference ||
            header.Header.TypeData != current.TypeData || header.Header.Labels.Count != current.Labels.Count ||
            current.Labels.Any(pair => !header.Header.Labels.TryGetValue(pair.Key, out var value) || pair.Value != value))
            throw RootShape();

        var childEffects = turn.FoundationRootChildSends is null ? null :
            PrepareRootChildEffects(root, row, turn.FoundationRootChildSends);
        if (turn.FoundationRootChildSends is not null &&
            (!opening || childEffects is not { Starts.Length: 0, Inputs.Length: 0, Notice: not null })) throw RootShape();
        var journal = turn.Journal is null ? null : new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal);
        return new(journal, new RootParkOpening(root, current.Revision, opening, reason, DurableKeyJson.Write(fault), envelopes, returned,
            row.Suspended, current.Jobs, current.NextJobGeneration, row.Model, RootSelfIssuer)
            { ChildEffects = childEffects, RetriesInitialTurn = retry, Publication = publication });
    }

    private static TurnCommit WithoutOperators(TurnCommit turn)
    {
        bool Ordinary(InboxKey key) => !PostgresRootAdmission.IsOperatorOccurrence(key);
        var command = turn.FoundationRootOperator;
        if (turn.FoundationKept is not { } kept || turn.FoundationRootParkInputs is not { } inputs ||
            command is not null && (Ordinary(command.InboxKey) || turn.Done is not [var only] || only != command.InboxKey)) throw RootShape();
        return turn with
        {
            Done = turn.Done.Where(Ordinary).ToArray(), FoundationRootOperator = null,
            FoundationKept = kept.Where(entry => Ordinary(entry.Key)).ToDictionary(),
            FoundationRootParkInputs = inputs.Where(input => Ordinary(input.InboxKey)).ToArray()
        };
    }

    // Whether a Park keep marks pending Park commands unseen, and so whether their Park facts let the owner forget a
    // copy read ahead of the keep. Composed parked-operator sets only: shipped formats keep their behaviour, where a stale
    // Recover fails its commit and the next owner reads it again.
    internal static bool RereadsParkFacts(KernelDb db) => db.UsesRootParkedOperators;

    // A stored operator header that names a Park.
    internal const string ParkSelectedOperator = "%\"Park\":{%";

    internal sealed record LockedParkCheckpoint(long At, long? ParkAt, long? OpenRevision, byte[] StateDigest, byte[] HeaderDigest, int StateVersion);

    internal sealed record RootParkOpening(WorkerRoot Root, long Expected, bool Opening, ParkKeepReason Reason, string EncodedFault,
        IReadOnlyList<Message> Inputs, string[] Returned, bool Suspended, string? Jobs, long? NextJobGeneration, string Model,
        FoundationSelfIssuer? SelfIssuer)
        : QualifiedRootCheckpoint(checked(Expected + 1))
    {
        internal RootChildEffects? ChildEffects { get; init; }
        internal bool RetriesInitialTurn { get; init; }
        internal RootPublicationPark? Publication { get; init; }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken cancellationToken)
        {
            if (!db.UsesRootParkOpening || !Opening && !db.UsesRootParkArrivals || RetriesInitialTurn && !db.UsesRootInlinePromotion)
                return false;
            return await ParkCheckpointStatements.For(db).BindOpeningAsync(db, this, cancellationToken);
        }
    }

    private static Task<bool> VerifyRootParkProjectionAsync(KernelDb db, string tenant, string reference, long revision,
        string fault, CancellationToken token) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS (SELECT 1 FROM "FoundationActorList" WHERE "Tenant" = {tenant} AND "Reference" = {reference}
            AND "Status" = {(int)InstanceStatus.Faulted} AND "ParkRevision" = {revision} AND "ParkFault" = {fault}
            AND "ParkAt" > 0 AND "EndedAt" IS NULL AND "TerminalRevision" IS NULL) AS "Value"
        """).SingleAsync(token);

    internal static bool ParkInputsMatch(IEnumerable<Message> decoded, IEnumerable<Message> expected) =>
        decoded.OrderBy(input => input.InboxKey.Id, StringComparer.Ordinal)
            .SequenceEqual(expected.OrderBy(input => input.InboxKey.Id, StringComparer.Ordinal));
}
