using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private sealed record LockedRoot(string Header, long ContentBytes, int HeaderBytes);

    private sealed record RootTurnCheckpoint(string Tenant, string Reference, RootImage Current, InstanceStatus Status,
        string State, string Header, byte[]? Wire, long Growth, int StateVersion, Message[] Inputs, FoundationSelfIssuer? Issue, string[]? Recalls,
        bool? OperatorSuspension, bool OperatorTermination, RootJobState? JobState, RootJobCompletion? JobCompletion, bool TimedJob,
        IReadOnlyList<FoundationValue>? Values, string[]? SettledJobs = null, bool WithheldInputs = false)
        : QualifiedRootCheckpoint(checked(Current.Revision + 1))
    {
        internal RootChildEffects? ChildEffects { get; init; }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken cancellationToken)
        {
            if (db.UsesSqliteRootRuntime) return await BindSqliteRootTurnAsync(db, this, cancellationToken);
            var family = RootStatePrefix(db);
            var jobs = JobState is null ? Current.Jobs : JobState.Jobs;
            var terminalHeader = db.UsesRootTermination && Status == InstanceStatus.Running
                ? RootTerminalHeaderBytes(Current.Model, Current.Definition) : 0;
            var reserve = Math.Max(0, terminalHeader - System.Text.Encoding.UTF8.GetByteCount(Header));
            var projectedBytes = db.UsesRootStableBody ? StableContentBytes(family, State, Header, Wire, jobs, reserve, Status == InstanceStatus.Running ? Growth : 0)
                : await MeasureRootContentAsync(db, family.Length + reserve, State, Header, jobs, cancellationToken,
                    comparePriorSize: true);
            var overBudget = projectedBytes > RootContentBytes;

            var home = new InstanceRef(Current.Actor.Id).Partition;
            var locked = await db.Database.SqlQuery<LockedRoot>($"""
                SELECT i."FoundationHeader" AS "Header", CASE WHEN {overBudget}
                    THEN octet_length(i."State")::bigint + octet_length(i."FoundationHeader") + coalesce(octet_length(i."Jobs"), 0)
                    ELSE 0 END AS "ContentBytes",
                    CASE WHEN {overBudget} THEN octet_length(i."FoundationHeader") ELSE 0 END AS "HeaderBytes"
                FROM "Instances" i JOIN "FoundationRootBirths" b
                    ON b."Reference" = i."FoundationReference" AND b."Tenant" = i."FoundationTenant"
                    AND b."Actor" = i."Id" AND b."Partition" = i."Partition"
                WHERE b."Reference" = {Reference} AND b."Tenant" = {Tenant} AND b."Creation" = {Current.Actor.Creation}
                    AND i."Id" = {Current.Actor.Id} AND i."Partition" = {home} AND i."Revision" = {Current.Revision}
                    AND i."Status" = {(int)InstanceStatus.Running} AND NOT i."Retired" AND i."Suspended" = {Current.Suspended}
                    AND i."FoundationTerminalAt" IS NULL AND i."FoundationTerminalRevision" IS NULL
                    AND i."Jobs" IS NOT DISTINCT FROM {Current.Jobs} AND i."NextJobGeneration" IS NOT DISTINCT FROM {Current.NextJobGeneration}
                FOR UPDATE OF i
                """).ToListAsync(cancellationToken);
            if (locked is not [var prior]) return false;
            var old = DurableKeyJson.Read<RootHeader>(prior.Header);
            if (old.Model != Current.Model || old.Definition != Current.Definition) return false;

            // Compare an old over-budget row under the exact locked revision. The
            // physical write and its projection may each stay put or shrink.
            var contentBytes = projectedBytes - reserve;
            var priorProjection = prior.ContentBytes + Math.Max(0, terminalHeader - prior.HeaderBytes);
            if (overBudget && (db.UsesRootStableBody || contentBytes > Math.Max(RootContentBytes, prior.ContentBytes) ||
                projectedBytes > Math.Max(RootContentBytes, priorProjection)))
                throw new StoreException(Failure.Definite, RootContentFailure);

            if (OperatorSuspension is not null && !db.UsesRootOperatorProtocol || OperatorTermination && !db.UsesRootTermination)
                return false;
            var ended = Status is InstanceStatus.Finished or InstanceStatus.Faulted or InstanceStatus.Cancelled;
            var nextJobGeneration = JobState is null ? Current.NextJobGeneration : JobState.NextGeneration;
            if (ConsumesOnlyOwnInputs && await BindOwnInputsAsync(db, family, home, jobs, nextJobGeneration, ended, cancellationToken) is { } bound)
                return bound;
            if (TimedJob)
            {
                if (!await ConsumeRootTimedInputsAsync(db, Current.Actor, Inputs, JobCompletion, cancellationToken)) return false;
            }
            else if (Inputs is [var job] && job.Kind == Kinds.Job)
            {
                if (Current.Suspended || JobCompletion is not { } completed ||
                    !await ConsumeRootJobAsync(db, Current.Actor, completed.Original, cancellationToken)) return false;
            }
            else if (!await SettleRootInputsAsync(db, Reference, Current.Actor, Inputs.Select(input => input.InboxKey).ToArray(), Inputs, Issue,
                         Current.Suspended || WithheldInputs, cancellationToken)) return false;
            if (Recalls is { Length: > 0 })
            {
                // A recall is idempotent. Only an existing private row addressed by this creation changes.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM "Messages" WHERE "InboxScope" = {RootSelfScope} AND "Id" = ANY({Recalls})
                        AND "Target" = {Current.Actor.Id} AND "Sender" = {Current.Actor.Id} AND "Partition" = {home}
                        AND ("Kind" = {RootSelfWire} OR {db.UsesRootPrivateParkInputs} AND "Kind" = {RootSelfTimerWire})
                        AND "EventMatch" IS NULL AND "KeepUntil" IS NULL AND NOT "Done"
                    """, cancellationToken);
            }
            if (SettledJobs is { Length: > 0 } && !await DeleteRootTimedRowsAsync(db, Current.Actor, SettledJobs, cancellationToken))
                return false;
            if (ended && !await ClearTerminalRootSelfAsync(db, Current.Actor, home, Current.Revision, Issue, includeImmediate: false, cancellationToken))
                return false;
            // This preview cannot create or discharge qualified waits. A terminal commit may fulfil
            // UnsubscribeAll here only when the exact root has no physical subscriptions.
            var encoded = family + State;
            var updated = await db.Database.ExecuteSqlInterpolatedAsync(AddRootWire(db, $"""
                UPDATE "Instances" SET "State" = {encoded}, "FoundationHeader" = {Header}, "StateVersion" = {StateVersion}, /*root-wire*/
                    "Status" = {(int)Status}, "Revision" = {JournalRevision}, "FoundationWriteRevision" = {JournalRevision},
                    "Suspended" = {OperatorSuspension ?? Current.Suspended},
                    "Jobs" = {jobs}, "NextJobGeneration" = {nextJobGeneration},
                    "Children" = CASE WHEN {ChildEffects is not null} THEN {ChildEffects?.Children} ELSE "Children" END,
                    "FoundationTerminalRevision" = CASE WHEN {ended} THEN {JournalRevision} ELSE NULL END,
                    "FoundationTerminalAt" = CASE WHEN {ended} THEN floor(extract(epoch from clock_timestamp()) * 1000)::bigint ELSE NULL END
                WHERE "Id" = {Current.Actor.Id} AND "Partition" = {home} AND "FoundationTenant" = {Tenant}
                    AND "FoundationReference" = {Reference} AND "Revision" = {Current.Revision}
                    AND (NOT {ended} OR NOT EXISTS (SELECT 1 FROM "Subscriptions"
                        WHERE "Instance" = {Current.Actor.Id}))
                """, Wire), cancellationToken);
            if (updated == 1) await WriteRootListAsync(db, Current.Actor.Id, Header, cancellationToken);
            return updated == 1 && (ChildEffects is null || await ChildEffects.BindAsync(db, Tenant, cancellationToken)) &&
                (Values is not { Count: > 0 } values ||
                await WriteRootValuesAsync(db, Current.Actor, values, cancellationToken));
        }
        // The common continuation: a running root that takes its own timers or sends and nothing else. No job, child,
        // value, recall, operator command or suspension is involved.
        private bool ConsumesOnlyOwnInputs => Issue is not null && Current is { Suspended: false, Actor.Creation: 1 } && !WithheldInputs &&
            !TimedJob && JobCompletion is null && Inputs.Length > 0 &&
            Array.TrueForAll(Inputs, input => input.InboxKey is { Scope: -1, Match: null } && input.Kind is not (Kinds.Job or Kinds.Cascade)) &&
            (Recalls is null or { Length: 0 }) && (SettledJobs is null or { Length: 0 }) && OperatorSuspension is null &&
            !OperatorTermination && (Values is null or { Count: 0 }) &&
            // A store that takes children attaches their descriptor to every turn. One with no child work only carries the
            // registry, which the update writes as the separate statement does.
            ChildEffects is null or { Starts.Length: 0, Inputs.Length: 0, Notice: null, Cascade: null, PendingBirths: null };

        // Settle, consume and update in one statement, after the exact revision is locked. The steps and their
        // predicates are those of the separate statements below; here one round trip carries them. The sub-statements
        // of one WITH run in no fixed order, so each takes its input from the one before it: the delete takes its rows
        // from the locked prefix, and the update counts what the delete returned. The statement
        // returns the settled rows only when the update applied, which needs every input consumed and, for a root that
        // ends, no other timer of this creation left. The envelopes are compared in the process afterwards; a
        // difference fails the bind. The caller must then roll the transaction back, as for any bind that fails,
        // because this statement has applied. Null means the statement did not apply: the separate statements then
        // decide. They find either a root with timers left to clear, which this statement did not touch, or inputs
        // that are not the expected ones, and fail. In the second case this statement may have deleted some of the
        // rows already, which the failing bind rolls back as well.
        private async Task<bool?> BindOwnInputsAsync(KernelDb db, string family, int home, string? jobs, long? nextJobGeneration,
            bool ended, CancellationToken cancellationToken)
        {
            if (Inputs.Any(input => input.InboxKey.Id.StartsWith(ChildCascadePrefix(Reference), StringComparison.Ordinal))) return null;
            var consumed = Inputs.Select(input => input.InboxKey.Id).ToArray();
            var origin = CreationProtocol.Origin(Current.Actor.Id, Current.Actor.Creation);
            var cohort = db.UsesRootParkRecovery
                ? $"""AND EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = m."Target" AND i."Partition" = m."Partition" {RootReleasedCohortFilter(db)})""" : "";
            // A root that ends clears its remaining timers page by page with an authenticity check in the process. When
            // it has none, which is the usual case, there is nothing to clear.
            var residual = ended && db.UsesRootPrivateParkInputs ? $"""
                SELECT 1 FROM "Messages" r WHERE r."Target" = /*actor*/ AND r."Partition" = /*home*/ AND {UnkeptRootSelf}
                    AND r."Sender" = /*actor*/ AND r."Start" IS NULL AND r."KeepUntil" IS NULL AND r."ReplyTo" IS NULL AND r."JobGeneration" = 0
                    AND r."Kind" = '{RootSelfTimerWire}' AND r."Payload" IS NOT NULL
                    AND r."Id" COLLATE "C" > /*origin-from*/ AND r."Id" COLLATE "C" < /*origin-until*/ AND r."Id" <> ALL(/*consumed*/)
                LIMIT 1
                """ : "SELECT 1 WHERE false";
            FormattableString statement = $"""
                WITH settled AS MATERIALIZED (
                    SELECT * FROM "FoundationRootMessages" m WHERE "Target" = {Current.Actor.Id} AND "Partition" = {home}
                        AND ("InboxScope" = {InboxKey.FoundationOccurrenceScope} OR "InboxScope" = {RootSelfScope}) AND "EventMatch" IS NULL
                        AND NOT "Done" AND "Due" <= /*clock*/ /*cohort*/
                    ORDER BY "Seq" LIMIT {consumed.Length} FOR UPDATE OF m
                ), residual AS MATERIALIZED (/*residual*/), consumed AS (
                    DELETE FROM "Messages" d USING settled s WHERE d."InboxScope" = {RootSelfScope} AND d."Id" = ANY({consumed})
                        AND s."Id" = d."Id" AND s."InboxScope" = d."InboxScope"
                        AND d."Target" = {Current.Actor.Id} AND d."Partition" = {home} AND NOT d."Done" AND d."EventMatch" IS NULL
                        AND d."KeepUntil" IS NULL AND NOT EXISTS (SELECT 1 FROM residual)
                        AND (NOT {ended} OR NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = {Current.Actor.Id}))
                    RETURNING d."Id"
                ), updated AS (
                    UPDATE "Instances" SET "State" = {family + State}, "FoundationHeader" = {Header}, "StateVersion" = {StateVersion}, /*root-wire*/
                        "Status" = {(int)Status}, "Revision" = {JournalRevision}, "FoundationWriteRevision" = {JournalRevision},
                        "Suspended" = {Current.Suspended}, "Jobs" = {jobs}, "NextJobGeneration" = {nextJobGeneration},
                        "Children" = CASE WHEN {ChildEffects is not null} THEN {ChildEffects?.Children} ELSE "Children" END,
                        "FoundationTerminalRevision" = CASE WHEN {ended} THEN {JournalRevision} ELSE NULL END,
                        "FoundationTerminalAt" = CASE WHEN {ended} THEN /*clock*/ ELSE NULL END
                    WHERE "Id" = {Current.Actor.Id} AND "Partition" = {home} AND "FoundationTenant" = {Tenant}
                        AND "FoundationReference" = {Reference} AND "Revision" = {Current.Revision}
                        AND (NOT {ended} OR NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = {Current.Actor.Id}))
                        AND (SELECT count(*) FROM consumed) = {consumed.Length} AND NOT EXISTS (SELECT 1 FROM residual)
                    RETURNING "Id"
                )
                SELECT settled.* FROM settled WHERE EXISTS (SELECT 1 FROM updated) ORDER BY settled."Seq"
                """;
            // The fragments carry no parameters of their own. The residual check reuses four of the statement's.
            var arguments = statement.GetArguments().ToList();
            string Argument(object? value) { arguments.Add(value); return "{" + (arguments.Count - 1) + "}"; }
            var format = statement.Format
                .Replace("/*residual*/", residual.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), StringComparison.Ordinal)
                .Replace("/*cohort*/", cohort.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), StringComparison.Ordinal)
                .Replace("/*clock*/", RootClockMilliseconds, StringComparison.Ordinal);
            if (format.Contains("/*actor*/", StringComparison.Ordinal))
                format = format.Replace("/*actor*/", Argument(Current.Actor.Id), StringComparison.Ordinal)
                    .Replace("/*home*/", Argument(home), StringComparison.Ordinal)
                    .Replace("/*origin-from*/", Argument(origin + "#"), StringComparison.Ordinal)
                    .Replace("/*origin-until*/", Argument(origin + "$"), StringComparison.Ordinal)
                    .Replace("/*consumed*/", Argument(consumed), StringComparison.Ordinal);
            var rows = await db.Messages.FromSqlInterpolated(AddRootWire(db,
                System.Runtime.CompilerServices.FormattableStringFactory.Create(format, [.. arguments]), Wire))
                .AsNoTracking().ToListAsync(cancellationToken);
            if (rows.Count == 0) return null;
            await WriteRootListAsync(db, Current.Actor.Id, Header, cancellationToken);
            return MatchesSettledInputs(db, rows, Reference, Current.Actor, Inputs.Select(input => input.InboxKey).ToArray(), Inputs, Issue) &&
                (ChildEffects is null || await ChildEffects.BindAsync(db, Tenant, cancellationToken));
        }
    }

    // The rows locked for settlement are exactly the expected inputs, in order and envelope for envelope.
    private static bool MatchesSettledInputs(KernelDb db, List<MessageEntity> rows, string reference, CreationAddress actor,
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
    private static async Task<bool> SettleRootInputsAsync(KernelDb db, string reference, CreationAddress actor, IReadOnlyList<InboxKey> expected,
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
