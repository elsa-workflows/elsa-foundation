using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record LockedRoot(string Header, long ContentBytes, int HeaderBytes);

    internal sealed record RootTurnCheckpoint(string Tenant, string Reference, RootImage Current, InstanceStatus Status,
        string State, string Header, byte[]? Wire, long Growth, int StateVersion, Message[] Inputs, FoundationSelfIssuer? Issue, string[]? Recalls,
        bool? OperatorSuspension, bool OperatorTermination, RootJobState? JobState, RootJobCompletion? JobCompletion, bool TimedJob,
        IReadOnlyList<FoundationValue>? Values, string[]? SettledJobs = null, bool WithheldInputs = false)
        : QualifiedRootCheckpoint(checked(Current.Revision + 1))
    {
        internal RootChildEffects? ChildEffects { get; init; }

        internal override Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken cancellationToken) =>
            RootCheckpointStatements.For(db).BindRootTurnAsync(db, this, cancellationToken);

        // The common continuation: a running root that takes its own timers or sends and nothing else. No job, child,
        // value, recall, operator command or suspension is involved.
        internal bool ConsumesOnlyOwnInputs => Issue is not null && Current is { Suspended: false, Actor.Creation: 1 } && !WithheldInputs &&
            !TimedJob && JobCompletion is null && Inputs.Length > 0 &&
            Array.TrueForAll(Inputs, input => input.InboxKey is { Scope: -1, Match: null } && input.Kind is not (Kinds.Job or Kinds.Cascade)) &&
            (Recalls is null or { Length: 0 }) && (SettledJobs is null or { Length: 0 }) && OperatorSuspension is null &&
            !OperatorTermination && (Values is null or { Count: 0 }) &&
            // A store that takes children attaches their descriptor to every turn. One with no child work only carries the
            // registry, which the update writes as the separate statement does.
            ChildEffects is null or { Starts.Length: 0, Inputs.Length: 0, Notice: null, Cascade: null, PendingBirths: null };

    }

    // The rows locked for settlement are exactly the expected inputs, in order and envelope for envelope.
    internal static bool MatchesSettledInputs(KernelDb db, List<MessageEntity> rows, string reference, CreationAddress actor,
        IReadOnlyList<InboxKey> expected, Message[]? expectedEnvelopes, FoundationSelfIssuer? issue) =>
        MatchesSettledInputs(db, rows, reference, actor, expected, expectedEnvelopes, issue, out _);

    private static bool MatchesSettledInputs(KernelDb db, List<MessageEntity> rows, string reference, CreationAddress actor,
        IReadOnlyList<InboxKey> expected, Message[]? expectedEnvelopes, FoundationSelfIssuer? issue, out Message[] messages)
    {
        messages = [];
        if (!db.UsesRootOperatorProtocol && rows.Any(row => PostgresRootAdmission.IsOperatorOccurrence(new(row.Id, row.InboxScope))))
            return false;
        if (issue is null && rows.Any(row => row.InboxScope == RootSelfScope))
            return false;
        messages = rows.Select(row => DecodeRootInput(db, row, reference, issue)).ToArray();
        var decoded = messages;
        return SameInputs(decoded, expected) && !decoded.Any(m => m.TargetCreation != actor.Creation) &&
            (expectedEnvelopes is null || decoded.SequenceEqual(expectedEnvelopes));
    }

    // Both a model turn and a terminal no-turn disposition settle the same due FIFO prefix.
    internal static async Task<bool> SettleRootInputsAsync(KernelDb db, string reference, CreationAddress actor, IReadOnlyList<InboxKey> expected,
        Message[]? expectedEnvelopes, FoundationSelfIssuer? issue, bool suspended, CancellationToken cancellationToken,
        bool includePrivateInputs = true, bool parked = false, long? retentionMarker = null)
    {
        if (db.UsesSqliteRootRuntime)
            return await SettleSqliteRootInputsAsync(db, reference, actor, expected,
                expectedEnvelopes, suspended, cancellationToken, parked, includePrivateInputs ? issue : null);

        var home = new InstanceRef(actor.Id).Partition;
        var source = issue is null ? "\"Messages\"" : PostgresPrivateInboxView;
        var includePrivate = includePrivateInputs || db.UsesRootPrivateParkInputs && parked && !suspended;
        var cascadeOnly = db.UsesRootChildren && expected.Any(key => key.Id.StartsWith(ChildCascadePrefix(reference), StringComparison.Ordinal))
            ? "AND " + RootChildCascadeRow : "";
        var operatorOnly = !suspended ? "" : db.UsesRootChildren && !parked ? $"""
            AND (m."Id" LIKE 'operator/%' OR EXISTS (SELECT 1 FROM "Instances" i
                WHERE i."Id" = m."Target" AND i."Partition" = m."Partition" AND {RootChildTerminatePredicate("m", "i")}))
            """ : """AND "Id" LIKE 'operator/%'""";
        var parkArrivals = parked && db.UsesRootComposedParkRecovery ? """AND ("ReplyTo" IS NULL OR "Id" LIKE 'operator/%')""" : "";
        var childPark = parked && db.UsesRootChildren ? $"""
            AND EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = m."Target" AND i."Partition" = m."Partition"
                AND {RootChildParkInputs("m", "i")})
            """ : "";
        // The settled prefix follows the poll's order, which puts a pending released cohort first.
        var cohort = db.UsesRootParkRecovery && !(db.UsesRootComposedParkRecovery && (parked || suspended))
            ? $"""AND EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = m."Target" AND i."Partition" = m."Partition" {RootReleasedCohortFilter(db)})""" : "";
        var rows = await db.Messages.FromSqlRaw($$"""
            SELECT * FROM {{source}} m WHERE "Target" = {0} AND "Partition" = {1}
                AND ("InboxScope" = {2} OR {5} AND "InboxScope" = {3}) AND "EventMatch" IS NULL
                AND NOT "Done" AND "Due" <= {{RootClockMilliseconds}} {{operatorOnly}} {{parkArrivals}} {{childPark}} {{cohort}} {{cascadeOnly}}
            ORDER BY "Seq" LIMIT {4} FOR UPDATE OF m
            """, actor.Id, home, InboxKey.FoundationOccurrenceScope, RootSelfScope, expected.Count, includePrivate).AsNoTracking().ToListAsync(cancellationToken);
        if (!MatchesSettledInputs(db, rows, reference, actor, expected, expectedEnvelopes, issue, out var messages)) return false;

        var consumed = expected.Where(k => k.Scope == -1).Select(k => k.Id).ToArray();
        if (consumed.Length > 0 && await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "InboxScope" = {RootSelfScope} AND "Id" = ANY({consumed})
                 AND "Target" = {actor.Id} AND "Partition" = {home} AND NOT "Done" AND "EventMatch" IS NULL AND "KeepUntil" IS NULL
            """, cancellationToken) != consumed.Length) return false;
        var notices = messages.Where(message => message.FoundationRootChildNotice || message.FoundationRootChildInput || message.Kind == Kinds.Cascade).Select(message => message.InboxKey.Id).ToArray();
        if (notices.Length > 0 && await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "Id" = ANY({notices})
                AND "Target" = {actor.Id} AND "Partition" = {home} AND NOT "Done" AND "EventMatch" IS NULL AND "KeepUntil" IS NULL
            """, cancellationToken) != notices.Length) return false;
        var ids = expected.Where(k => k.Scope == InboxKey.FoundationOccurrenceScope && !notices.Contains(k.Id)).Select(k => k.Id).ToArray();
        if (ids.Length == 0) return true;
        var settled = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Messages" SET "Done" = true, "Payload" = NULL, "Start" = NULL, "ReplyTo" = NULL
            WHERE "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "Id" = ANY({ids}) AND "EventMatch" IS NULL
                AND NOT "Done" AND "Target" = {actor.Id} AND "Partition" = {home} AND "KeepUntil" IS NOT NULL
                AND ({retentionMarker}::bigint IS NULL OR EXISTS (SELECT 1 FROM pg_catalog.pg_class marker
                    JOIN pg_catalog.pg_class source ON source.oid = "Messages".tableoid AND source.relnamespace = marker.relnamespace
                    WHERE marker.oid::bigint = {retentionMarker} AND marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"')))
            """, cancellationToken);
        return settled == ids.Length;
    }

    private static Message DecodeRootInput(KernelDb db, MessageEntity row, string reference, FoundationSelfIssuer? issue, bool jobs = false, bool timed = false) =>
        row.InboxScope switch
        {
            RootJobScope => jobs ? DecodeRootJob(row) : throw RootShape(),
            RootTimedJobScope => timed ? DecodeRootTimedRow(row) : throw RootShape(),
            RootSelfScope => DecodeRootSelf(row, issue),
            InboxKey.FoundationOccurrenceScope when db.UsesRootChildren && IsStoredRootChildNotice(row.Start) =>
                DecodeRootChildNotice(row, reference, sqlite: db.UsesSqliteRootRuntime),
            InboxKey.FoundationOccurrenceScope when db.UsesRootChildren && IsStoredRootChildInput(row.Start) =>
                DecodeRootChildInput(row, reference),
            InboxKey.FoundationOccurrenceScope when db.UsesRootChildren && row.Start == RootChildCascadeWire =>
                DecodeChildCascadeControl(row, reference),
            _ => PostgresRootAdmission.IsOperatorOccurrence(new(row.Id, row.InboxScope))
                ? db.UsesSqliteRootRuntime
                    ? PostgresRootAdmission.DecodeOperator(row, reference, terminations: true, retirements: true,
                        terminateThenDelete: true, retentionDeletes: true, operatorReplies: true, parkedTerminate: true,
                        parkRecovery: db.UsesRootParkRecovery, composedRecovery: db.UsesRootComposedParkRecovery)
                    : PostgresRootAdmission.DecodeOperator(db, row, reference)
                : PostgresRootAdmission.DecodeDirect(row, reference, db.UsesRootReplyProtocol, db.UsesRootLiveEventWaits, db.UsesRootScheduleControls,
                    authoredEvents: db.UsesRootAuthoredEvents, publicEvents: db.UsesRootPublicEventStarts, keyedStarts: db.UsesRootKeyedStarts)
        };

    internal ValueTask<Committed> CommitRootTurnAsync(string tenant, string reference, RootImage current,
        IReadOnlyList<Message> inputs, PartitionFence fence, TimeSpan lease, InstanceStatus status, string? state, int stateVersion,
        string typeData, IReadOnlyDictionary<string, string> labels, string? journal, CancellationToken cancellationToken = default) =>
        CommitPreparedRootAsync(fence, lease, PrepareRootTurn(tenant, reference, current, inputs, fence, status, state, stateVersion, typeData, labels, journal), cancellationToken);

    private PreparedRoot PrepareRootTurn(string tenant, string reference, RootImage current,
        IReadOnlyList<Message> inputs, PartitionFence fence, InstanceStatus status, string? state, int stateVersion,
        string typeData, IReadOnlyDictionary<string, string> labels, string? journal, string[]? recalls = null, bool? operatorSuspension = null,
        RootJobState? jobState = null, RootJobCompletion? jobCompletion = null, bool timedJob = false,
        IReadOnlyList<FoundationValue>? values = null, bool operatorTermination = false, long terminalGrowth = 0, string[]? settledJobs = null,
        bool withheldInputs = false)
    {
        RequireQualifiedRootWriter();
        if (current is not { Revision: >= 1, Status: InstanceStatus.Running, Actor.Creation: 1 } ||
            new InstanceRef(current.Actor.Id).Partition != fence.Partition ||
            status is not (InstanceStatus.Running or InstanceStatus.Finished) &&
                !((timedJob || RootTimedJobSettlementEnabled) && status == InstanceStatus.Faulted) &&
                !(status == InstanceStatus.Cancelled && (operatorTermination ||
                    _rootChildReference is not null && inputs is [{ FoundationRootChildInput: true }])))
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
        var stable = RootStableBody;
        var (stored, header) = EncodeRootContent(current.Model, current.Definition, stable && state is not null ? StableBodyMarker : state, stateVersion, typeData, labels, journal);
        var wire = stable && state is not null ? RootSelfContent.Encode(state) : null;
        var image = new InstanceRow(current.Actor.Id, "", "", status, "null", checked(current.Revision + 1), null)
            .WithFoundationState(stored);
        var root = new RootTurnCheckpoint(tenant, reference, current, status, StoredState.Encode(image),
            header, wire, terminalGrowth, stateVersion, accepted, RootSelfIssuer, recalls, operatorSuspension, operatorTermination, jobState, jobCompletion, timedJob, values,
            settledJobs, withheldInputs);
        var turn = new TurnCommit(image.Id, null, null, [], [], [], [], [], journal);
        return new(turn, root);

        bool QualifiedInput(Message message) => timedJob || message.InboxKey.Scope == InboxKey.FoundationOccurrenceScope ||
            jobState is not null && accepted.Length == 1 && RootJobTicket.Read(message, current.Actor.Id, current.Model) is not null ||
            RootSelfIssuer is { } issue && issue.Allows(message.Due) && FoundationSelfSend.IsSelfInput(message, current.Actor.Id, current.Actor.Creation);
    }
}
