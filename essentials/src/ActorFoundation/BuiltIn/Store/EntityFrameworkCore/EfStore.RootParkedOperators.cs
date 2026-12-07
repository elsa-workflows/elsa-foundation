using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // S5a (#4229): a composed Park set refuses an operator command on a parked root with a journalled reason. The command
    // settles at the next revision and nothing else of the root, its Park or its inbox changes. S5b: a Terminate that names
    // the Park is refused only for a stale Park ("selection") or one larger than a page ("page"); otherwise it ends the root.
    // S5b-3b: a Delete that names the Park is refused for the same reasons.
    private async Task<PreparedRoot?> PrepareRootParkedRefusalAsync(WorkerRoot root, TurnCommit turn, CancellationToken token)
    {
        var command = turn.FoundationRootOperator!;
        // A clearing's own control is never refused: consuming it would strand the clearing, so its refusal fails closed.
        // S5b-3b: a Delete is also refused at its Open for a protected root or one whose protection cannot be read. At the
        // last page of its clearing, an unreadable answer keeps the page and either schedules a retry or stops the clearing.
        var facts = command.Operator?.RootParkFacts;
        var retries = command is { Kind: Kinds.Delete, Operator: { RootParkClear: true, RootParkMark: not null, RootParkWindow: >= 0 } }
            && facts is { FitsPage: true } && facts.Clearing == command.Id && facts.Mark == command.Operator.RootParkMark;
        var refusedCount = retries ? facts!.ProtectionRefusals : (long?)null;
        var stopClearing = retries && facts!.StopsForUnreadableProtection;
        var stoppedEntry = stopClearing ? FoundationRootParkFacts.ProtectionStopped(command.Id, facts!.Cleared) : null;
        string[] reasons = command.Operator?.RootParkMark is null ? ["parked"]
            : command is { Kind: Kinds.Terminate, Operator: { RootParkFacts: not null, RootParkClear: false } } ? ["selection", "outstanding", "clearing"]
            : command is { Kind: Kinds.Delete, Operator: { RootParkFacts: not null, RootParkClear: false } }
                ? ["selection", "outstanding", "clearing", "protected", "unavailable"]
            : retries && !stopClearing ? ["unavailable"] : [];
        // The refusal keeps the Suspended flag: a Park on a suspended root keeps it, as the in-memory reference does.
        if (turn.Row is not { Status: InstanceStatus.Faulted, Retired: false, FoundationDispatchHeader: { Terminal: null } header } row ||
            turn.Expected is not { } expected || turn.Done is not [var key] || key != command.InboxKey || !root.Owns(key) ||
            !PostgresRootAdmission.IsOperatorOccurrence(key) || command.Target.Id != root.Actor || command.TargetCreation != 1 ||
            (command.ReplyTo is not null) != (command.Operator?.RootHeldReply == true) ||
            command.Kind is not (Kinds.Suspend or Kinds.Resume or Kinds.Terminate or Kinds.Delete) ||
            !(stopClearing ? turn.Journal == stoppedEntry :
                reasons.Any(reason => turn.Journal == Json.Write(new { Outcome = "refused", Operation = command.Id, Reason = reason }))) ||
            turn != new TurnCommit(root.Actor, row, expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed,
                turn.Journal, Held: turn.Held)
                { FoundationRootOperator = command } || turn.Consumed.Count + turn.Sent.Count + turn.Subscribed.Count +
                turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 })
            throw RootShape();

        var current = await ReadFirstRootAsync(root.Tenant, root.Reference, token);
        if (current is not { Status: InstanceStatus.Faulted, TerminalRevision: null } || current.Revision != expected) return null;
        // The owner's row may carry the fault text the Park opened with; the refusal writes neither it nor anything but the revision.
        if (row != WorkerRow(root, current) with { Revision = checked(expected + 1), Fault = row.Fault, FoundationDispatchHeader = header } ||
            header.Tenant != root.Tenant || header.Reference != root.Reference)
            throw RootShape();
        return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal),
            new RootParkedRefusal(root, expected, WithoutParkFacts(command)!, row.Suspended, refusedCount,
                _rootChildReference is null ? null : RootSelfIssuer));
    }

    private async Task<PreparedRoot?> PrepareRecoveredParkRefusalAsync(WorkerRoot root, TurnCommit turn, Message command, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootParkRecovery || !db.UsesRootParkedOperators ||
            turn.Row is not { Status: InstanceStatus.Running, FoundationDispatchHeader: { Terminal: null } header } row ||
            turn.Expected is not { } expected || turn.Done is not [var key] || key != command.InboxKey || !root.Owns(key) ||
            !PostgresRootAdmission.IsOperatorOccurrence(key) || command.Target.Id != root.Actor || command.TargetCreation != 1 ||
            turn.Journal != Json.Write(new { Outcome = "refused", Operation = command.Id, Reason = "selection" }) ||
            turn.Consumed.Count + turn.Sent.Count + turn.Subscribed.Count + turn.Unsubscribed.Count != 0 ||
            turn.Held is { Count: > 0 } || turn != new TurnCommit(root.Actor, row, expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed,
                turn.Journal, Held: turn.Held)
                { FoundationRootOperator = command })
            throw RootShape();

        var current = await ReadFirstRootAsync(root.Tenant, root.Reference, token);
        if (current is not { Status: InstanceStatus.Running, ParkAt: null, TerminalRevision: null, TerminalAt: null } || current.Revision != expected)
            return null;
        if (row != WorkerRow(root, current) with { Revision = checked(expected + 1), FoundationDispatchHeader = header } ||
            header.Tenant != root.Tenant || header.Reference != root.Reference)
            throw RootShape();
        return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal),
            new RecoveredParkRefusal(root, expected, WithoutParkFacts(command)!, current.Suspended,
                AuthoredWithholding(root, current), RootSelfIssuer));
    }

    private sealed record RecoveredParkRefusal(WorkerRoot Root, long Expected, Message Command, bool Suspended,
        bool WithheldInputs, FoundationSelfIssuer? Issue)
        : QualifiedRootCheckpoint(checked(Expected + 1))
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            if (!db.UsesRootParkRecovery || !db.UsesRootParkedOperators) return false;
            var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Instances" SET "Revision" = {JournalRevision}, "FoundationWriteRevision" = {JournalRevision}
                WHERE "Id" = {Root.Actor} AND "Partition" = {Root.Partition} AND "Revision" = {Expected}
                    AND "Status" = {(int)InstanceStatus.Running} AND NOT "Retired" AND "Suspended" = {Suspended}
                    AND "FoundationParkAt" IS NULL AND "FoundationParkRevision" IS NULL
                    AND "FoundationTerminalAt" IS NULL AND "FoundationTerminalRevision" IS NULL
                    AND "FoundationTenant" = {Root.Tenant} AND "FoundationReference" = {Root.Reference}
                    AND EXISTS (SELECT 1 FROM "FoundationRootBirths" WHERE "Tenant" = {Root.Tenant}
                        AND "Reference" = {Root.Reference} AND "Actor" = {Root.Actor} AND "Partition" = {Root.Partition} AND "Creation" = 1)
                """, token);
            if (updated == 1) await WriteRootListAsync(db, Root.Actor, null, token);
            return updated == 1 && await SettleRootInputsAsync(db, Root.Reference, new(Root.Actor, 1), [Command.InboxKey], [Command],
                Issue, Suspended || WithheldInputs, token);
        }
    }

    // S5b-3b: the backoff before a Delete's last page runs again after its protection could not be read: one second,
    // doubling with each earlier refusal of that page, at most thirty seconds.
    internal static long ParkRetryDelay(long refusals) => Math.Min(1_000L << (int)Math.Min(refusals, 5), 30_000L);

    private static Task<long> ReadParkProtectionRefusalsAsync(KernelDb db, string actor, int partition, string operation, long before,
        CancellationToken token)
    {
        var sql = ParkProtectionRefusalsSql("{0}", "{1}", "{2}", MatchesParkProtectionRefusal(db, "{3}"));
        if (db.UsesSqliteRootRuntime)
            sql = RenderSqliteOutcomePrefixes(sql).Replace("GLOB '{", "GLOB '{{", StringComparison.Ordinal);
        return db.Database.SqlQueryRaw<long>(sql, actor, partition, before, operation).SingleAsync(token);
    }

    private static string MatchesParkProtectionRefusal(KernelDb db, string operation)
    {
        var fields = db.UsesSqliteShippedInstall
            ? $$"""
                json_type(r."Entries", '$.Operation') = 'text'
                    AND json_extract(r."Entries", '$.Operation') = {{operation}}
                    AND json_extract(r."Entries", '$.Reason') = 'unavailable'
                    AND json_remove(r."Entries", '$.Outcome', '$.Operation', '$.Reason') = json_object()
                """
            : $$"""
                r."Entries"::jsonb = pg_catalog.jsonb_build_object('Outcome', 'refused', 'Operation', {{operation}}::text, 'Reason', 'unavailable')
                """;
        return $$$"""
            CASE WHEN r."Entries" LIKE '{{"Outcome":"refused",%' AND {{{ValidParkOutcomeJson(db, "r")}}}
                THEN {{{fields}}} ELSE false END
            """;
    }

    // The outcome prefix indexes a journal entry. Its JSON must also decode before it can count as a refusal.
    private static string ValidParkOutcomeJson(KernelDb db, string journal) => db.UsesSqliteShippedInstall
        ? $"""json_valid({journal}."Entries")"""
        : $"""{journal}."Entries" IS JSON OBJECT WITH UNIQUE KEYS AND pg_catalog.pg_input_is_valid({journal}."Entries", 'jsonb')""";

    // The latest Open starts a new retry budget, including when the operation ID has been reused.
    private static string ParkProtectionRefusalsSql(string actor, string partition, string before, string matchesRefusal) => $$$"""
        SELECT count(DISTINCT r."Revision") AS "Value" FROM "Journal" r
        WHERE r."Instance" = {{{actor}}} AND r."Partition" = {{{partition}}} AND r."Revision" < {{{before}}}
            AND r.{{{RootOutcomeEntry}}} AND {{{matchesRefusal}}}
            AND r."Revision" > (
                SELECT max(j."Revision") FROM "Journal" j
                WHERE j."Instance" = {{{actor}}} AND j."Partition" = {{{partition}}} AND j."Revision" < {{{before}}}
                    AND j.{{{RootOutcomeEntry}}} AND j."Entries" LIKE '{{"Outcome":"clearing",%'
            )
        """;

    // The polled envelope carries the Park facts read with it; the stored row does not.
    private static Message? WithoutParkFacts(Message? message) => message?.Operator is { RootParkFacts: not null } command
        ? message with { Operator = command with { RootParkFacts = null } } : message;

    // S5b: a Terminate that names the parked root's Park, and whose kept rows fit one page, ends the root in one fenced commit.
    // S5b-2: a larger Park opens a clearing ("clearing" entry) that clears the first page; each control clears the next page
    // (no entry), and the page that leaves nothing kept ends the root ("terminated" with the total). S5b-3b: a Delete that
    // names the Park clears it the same way; its end retires the root (retirement), or, for a protected row, keeps it Faulted
    // and suspended as it was, under a new terminal mark ("protected", "discarded").
    private async Task<PreparedRoot?> PrepareRootParkedTerminateAsync(WorkerRoot root, TurnCommit turn, CancellationToken token)
    {
        var command = turn.FoundationRootOperator!;
        var parentTerminate = _rootChildReference is not null && IsRootChildTerminate(command);
        var settled = parentTerminate ? turn.Consumed : turn.Done;
        if (turn.Row is not { Retired: false, FoundationDispatchHeader: { Terminal: null } header } row ||
            turn.Expected is not { } expected || settled is not [var key] || key != command.InboxKey || !root.Owns(key) ||
            turn.Consumed.Count + turn.Done.Count != 1 ||
            !PostgresRootAdmission.IsOperatorOccurrence(key) && !parentTerminate || command.Target.Id != root.Actor || command.TargetCreation != 1 ||
            command is not { Kind: Kinds.Terminate or Kinds.Delete, Operator: { RootParkMark: { } mark, RootParkWindow: >= 0, RootParkFacts: { } facts } } ||
            (command.ReplyTo is not null) != command.Operator.RootHeldReply || facts.Mark != mark ||
            (facts.Outstanding || (command.Kind == Kinds.Delete || command.Operator.RootThenDelete) && facts.Residue) && !command.Operator.RootParkClear ||
            facts.Clearing != (command.Operator.RootParkClear ? command.Id : null) || command.Operator.RootParkClear && command.ReplyTo is not null)
            throw RootShape();
        var ends = facts.FitsPage;
        var discards = ends && command.Kind == Kinds.Delete;
        // A Terminate-then-delete reaches this end only when the row is protected: it is terminated and kept. So does a Delete,
        // whose protected end discards the Park.
        var total = facts.Cleared + facts.Arrived + facts.Consumed;
        var journal = discards ? Json.Write(new { Outcome = "protected", Disposition = "discarded", Operation = command.Id, Cleared = total })
            : ends ? command.Operator.RootThenDelete
                ? Json.Write(new { Outcome = "protected", Disposition = "terminated", Operation = command.Id, Cleared = total })
                : Json.Write(new { Outcome = "terminated", Operation = command.Id, Cleared = total })
            : command.Operator.RootParkClear ? null : Json.Write(new { Outcome = "clearing", Operation = command.Id, Cleared = facts.Page });
        // A one-page Delete checked protection at its Open, so only a clearing's last page discards.
        if (row is not { Status: InstanceStatus.Cancelled or InstanceStatus.Faulted } || (row.Status == InstanceStatus.Cancelled) != (ends && !discards) ||
            discards && !command.Operator.RootParkClear ||
            ends && !discards && row.Suspended || turn.Journal != journal ||
            turn != new TurnCommit(root.Actor, row, expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed,
                turn.Journal, Unsubscribe: ends, Held: turn.Held)
                { FoundationRootOperator = command, FoundationRootChildSends = turn.FoundationRootChildSends, FoundationCascade = turn.FoundationCascade } ||
            turn.Sent.Count + turn.Subscribed.Count + turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 })
            throw RootShape();
        var current = await ReadFirstRootAsync(root.Tenant, root.Reference, token);
        if (current is not { Status: InstanceStatus.Faulted, TerminalRevision: null } || current.Revision != expected) return null;
        if (parentTerminate && (current.Parent is null || current.Parent != command.Sender || command.SenderCreation != 1)) return null;
        var sends = turn.FoundationRootChildSends;
        var attached = _rootChildReference is not null && !discards && current.Parent is not null && command.Kind == Kinds.Terminate;
        var endsAttached = attached && ends;
        RootChildEffects? effects = null;
        if (endsAttached)
        {
            if (sends?.LastOrDefault() != FoundationChildNotice.Create(row, null, final: true)) throw RootShape();
            effects = PrepareRootChildEffects(root, row, sends!) ?? throw RootShape();
        }
        else if (sends is not null) throw RootShape();
        if (endsAttached && (current.Children is not null || current.Jobs is not null))
        {
            if (turn.FoundationCascade is not { Input: null } cascade ||
                !JobRegistry.Read(current.Jobs).SequenceEqual(cascade.Entries.Jobs)) throw RootShape();
            if (!cascade.Entries.Children.IsEmpty)
                effects = WithPendingChildCascade(root, row, current, cascade, effects);
            else if (current.Children is not null) throw RootShape();
        }
        else if (turn.FoundationCascade is not null) throw RootShape();
        if (row != WorkerRow(root, current) with
            {
                Status = row.Status, Suspended = ends && !discards ? false : current.Suspended, Revision = checked(expected + 1), Fault = row.Fault,
                FoundationDispatchHeader = header, Children = endsAttached ? null : current.Children,
                Jobs = endsAttached ? null : current.Jobs
            } || header.Tenant != root.Tenant || header.Reference != root.Reference || header.Header.TypeData != current.TypeData ||
            header.Header.Labels.Count != current.Labels.Count ||
            current.Labels.Any(pair => !header.Header.Labels.TryGetValue(pair.Key, out var value) || pair.Value != value))
            throw RootShape();
        return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal),
            new RootParkedTerminate(root, expected, WithoutParkFacts(command)!, mark, facts.KeptDigest, current.Suspended,
                facts.Clearing, facts.Cleared, ends ? facts.Arrived + facts.Consumed : facts.Page, ends)
            {
                ChildEffects = effects,
                Children = attached ? current.Children : null,
                Jobs = attached ? current.Jobs : null,
                SelfIssuer = _rootChildReference is null ? null : RootSelfIssuer
            });
    }

    // The checkpoint writer's branch for that commit: a parked root becomes Cancelled and unsuspended with its Park mark
    // cleared and its terminal mark written, its fault kept, every kept row already cleared, no jobs, children, custom
    // handles or subscriptions, and the rest of the row unchanged, beside a "terminated" entry at its revision. The raw command is formatted, so the literal brace is doubled.
    // S5b-3b: in a set with retirement, the last page of a Delete's clearing that finds the row protected is the same write
    // with the row left Faulted and its Suspended flag kept, beside a "protected" "discarded" entry.
    private static string ParkedTerminateCheckpoint(KernelDb db)
    {
        var Parked = ParkedClearingRow(db);
        const string columns = """
            ROW(_."State", _."StateVersion", _."FoundationHeader", _."Fault", _."History", _."Jobs", _."Children", _."Parent",
                _."Model", _."Definition", _."NextJobGeneration", _."CustomHandles" /*wire*/)
            """;
        string Row(string side, bool endsAttached = false) => columns.Replace("_.", side + ".", StringComparison.Ordinal)
            .Replace("OLD.\"Children\"", ParkedRegistry("Children", endsAttached), StringComparison.Ordinal)
            .Replace("OLD.\"Jobs\"", ParkedRegistry("Jobs", endsAttached), StringComparison.Ordinal)
            .Replace("/*wire*/", db.UsesRootStableBody ? $""", {side}."FoundationStateWire" """ : "", StringComparison.Ordinal);
        static string ParkedRegistry(string column, bool endsAttached) => endsAttached
            ? $"""(CASE WHEN OLD."Parent" IS NOT NULL THEN NULL ELSE OLD."{column}" END)""" : $"OLD.\"{column}\"";
        var keptScope = db.UsesSqliteShippedInstall ? "" : db.UsesRootChildren
            ? $"{PostgresKeptParkInput(db, "k")} AND " : """k."InboxScope" = -4 AND """;
        const string pageKind = """ AND NEW."FoundationParkClearingKind" = OLD."FoundationParkClearingKind" """;
        string End(string ended, string kind, string entries) => $$$"""
            ({{{ended}}} AND NOT NEW."Retired"
                AND OLD."FoundationParkAt" IS NOT NULL AND OLD."FoundationParkRevision" > 0 AND OLD."FoundationTerminalRevision" IS NULL{{{ClearingKindMatches($"'{kind}'")}}}
                AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationParkRevision" IS NULL
                AND NEW."FoundationTerminalRevision" = NEW."Revision" AND NEW."FoundationTerminalAt" IS NOT NULL
                AND NEW."Jobs" IS NULL AND NEW."Children" IS NULL AND NEW."CustomHandles" IS NULL AND OLD."Fault" IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM "Subscriptions" s WHERE s."Instance" = NEW."Id")
                AND {{{Row("NEW")}}} IS NOT DISTINCT FROM {{{Row("OLD", db.UsesRootChildren && kind == Kinds.Terminate)}}}
                AND NOT EXISTS (SELECT 1 FROM "Messages" k WHERE k."Target" = NEW."Id" AND k."Partition" = NEW."Partition"
                    AND {{{keptScope}}}k."FoundationKeptBy" IS NOT NULL)
                AND EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id"
                    AND j."Revision" = NEW."Revision" AND ({{{entries}}})))
            """;
        // A discard is the last page of a clearing: a single page checked protection at its Open and never discards.
        var discard = db.UsesRootRetirement ? " OR /*discard-end*/ " + End(
            """OLD."Status" = 2 AND NEW."Status" = 2 AND NEW."Suspended" = OLD."Suspended" AND OLD."FoundationParkClearing" IS NOT NULL """, Kinds.Delete,
            """j."Entries" LIKE '{{"Outcome":"protected","Disposition":"discarded",%' """) : "";
        return End("""OLD."Status" = 2 AND NEW."Status" = 3 AND NOT NEW."Suspended" """, Kinds.Terminate,
            """j."Entries" LIKE '{{"Outcome":"terminated",%' OR j."Entries" LIKE '{{"Outcome":"protected","Disposition":"terminated",%' """) + discard + $$$"""

            OR /*clearing-open*/ (OLD."Status" = 2 AND NEW."Status" = 2 AND NOT NEW."Retired" AND NEW."Suspended" = OLD."Suspended"
                AND OLD."FoundationParkClearing" IS NULL AND NEW."FoundationParkClearing" IS NOT NULL AND NEW."FoundationParkCleared" > 0
                {{{Parked}}}
                AND EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id"
                    AND j."Revision" = NEW."Revision" AND j."Entries" LIKE '{{"Outcome":"clearing",%'))
            OR /*clearing-page*/ (OLD."Status" = 2 AND NEW."Status" = 2 AND NOT NEW."Retired" AND NEW."Suspended" = OLD."Suspended"
                AND OLD."FoundationParkClearing" IS NOT NULL AND NEW."FoundationParkClearing" = OLD."FoundationParkClearing"{{{pageKind}}}
                AND NEW."FoundationParkCleared" > OLD."FoundationParkCleared"
                {{{Parked}}}
                AND NOT EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id"
                    AND j."Revision" = NEW."Revision"))
            """;
    }

    // Select the stop transition before ordinary checkpoint branches can accept the same journal revision.
    private static string ParkClearingStopWrite(KernelDb db)
    {
        var entry = db.UsesSqliteShippedInstall
            ? """
                json_type(j."Entries", '$.Operation') = 'text'
                    AND json_extract(j."Entries", '$.Operation') = OLD."FoundationParkClearing"
                    AND json_extract(j."Entries", '$.Reason') = 'unavailable'
                    AND json_type(j."Entries", '$.Cleared') = 'integer'
                    AND json_extract(j."Entries", '$.Cleared') = OLD."FoundationParkCleared"
                    AND json_remove(j."Entries", '$.Outcome', '$.Operation', '$.Reason', '$.Cleared') = json_object()
                """
            : """
                j."Entries"::jsonb = pg_catalog.jsonb_build_object('Outcome', 'clearing-stopped',
                    'Operation', OLD."FoundationParkClearing", 'Reason', 'unavailable', 'Cleared', OLD."FoundationParkCleared")
                """;
        var matchesRefusal = MatchesParkProtectionRefusal(db, """OLD."FoundationParkClearing" """);
        var priorRefusals = ParkProtectionRefusalsSql("""NEW."Id" """, """NEW."Partition" """, """NEW."Revision" """, matchesRefusal);
        const string atRevision = """j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id" AND j."Revision" = NEW."Revision" """;
        // Repeat the partial index's predicate so the probe seeks to this revision of the actor, including on ordinary turns.
        var stopped = atRevision + $"AND j.{RootOutcomeEntry} " + """AND j."Entries" LIKE '{{"Outcome":"clearing-stopped",%' """;
        var kind = $""" AND OLD."FoundationParkClearingKind" = '{Kinds.Delete}' AND NEW."FoundationParkClearingKind" IS NULL """;
        return $$$"""
            CASE WHEN EXISTS (SELECT 1 FROM "Journal" j WHERE {{{stopped}}}) THEN
                OLD."Status" = 2 AND NEW."Status" = 2 AND NOT NEW."Retired" AND NEW."Suspended" = OLD."Suspended"
                AND OLD."FoundationParkClearing" IS NOT NULL AND NEW."FoundationParkClearing" IS NULL
                AND NEW."FoundationParkCleared" IS NULL{{{kind}}}
                {{{ParkedClearingRow(db)}}}
                AND EXISTS (SELECT 1 FROM "Journal" j WHERE {{{stopped}}}
                    AND CASE WHEN {{{ValidParkOutcomeJson(db, "j")}}} THEN {{{entry}}} ELSE false END)
                AND (SELECT count(*) FROM "Journal" j WHERE {{{atRevision}}}) = 1
                AND ({{{priorRefusals}}}) >= {{{FoundationRootParkFacts.MaxProtectionRefusals - 1}}}
            ELSE
            """;
    }

    // S5b-2: an open clearing's columns stay as they are, and a root whose Park is being cleared moves only beside a refused
    // entry, so no keep lands while a clearing is open.
    private const string ParkedClearingPinned = """
        AND ROW(NEW."FoundationParkClearing", NEW."FoundationParkCleared") IS NOT DISTINCT FROM ROW(OLD."FoundationParkClearing", OLD."FoundationParkCleared")
        """;
    private static string ParkedClearingUnchanged(KernelDb db) => ParkedClearingPinned + (db.UsesSqliteShippedInstall ? "" :
        """ AND NEW."FoundationParkClearingKind" IS NOT DISTINCT FROM OLD."FoundationParkClearingKind" """);
    private const string ParkedClearingKeeps = """
        AND (OLD."FoundationParkClearing" IS NULL OR EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition"
            AND j."Instance" = NEW."Id" AND j."Revision" = NEW."Revision" AND j."Entries" LIKE '{{"Outcome":"refused",%'))
        """;

    // An Open and a page keep the Park mark and everything but the revision and the clearing's columns.
    internal static string ParkedClearingRow(KernelDb db) => db.UsesRootStableBody
        ? ParkedClearingRowSql + """ AND NEW."FoundationStateWire" IS NOT DISTINCT FROM OLD."FoundationStateWire" """ : ParkedClearingRowSql;
    private const string ParkedClearingRowSql = """
        AND OLD."FoundationParkAt" IS NOT NULL AND NEW."FoundationParkAt" = OLD."FoundationParkAt"
                AND NEW."FoundationParkRevision" = OLD."FoundationParkRevision" AND NEW."FoundationTerminalRevision" IS NULL
                AND NEW."FoundationTerminalAt" IS NULL
                AND ROW(NEW."State", NEW."StateVersion", NEW."FoundationHeader", NEW."Fault", NEW."History", NEW."Jobs", NEW."Children",
                    NEW."Parent", NEW."Model", NEW."Definition", NEW."NextJobGeneration", NEW."CustomHandles")
                IS NOT DISTINCT FROM ROW(OLD."State", OLD."StateVersion", OLD."FoundationHeader", OLD."Fault", OLD."History", OLD."Jobs",
                    OLD."Children", OLD."Parent", OLD."Model", OLD."Definition", OLD."NextJobGeneration", OLD."CustomHandles")
        """;

    // Park retirement adds its Park mark and kept-input conditions to the common retirement footprint checks.
    // S5b-3b: a Delete retires it the same way, still Faulted; a Terminate-then-delete needs its capability.
    private static string ParkedRetirementCheckpoint(KernelDb db) => ParkedRetirementSql
        .Replace("/*retired-status*/", db.UsesRootTerminateThenDelete ? "IN (2, 3)" : "= 2", StringComparison.Ordinal)
        .Replace("/*retired-clearing-kind*/", ClearingKindMatches(
            $"""CASE WHEN NEW."Status" = 3 THEN '{Kinds.Terminate}' ELSE '{Kinds.Delete}' END"""), StringComparison.Ordinal);

    private static string ClearingKindMatches(string kind) =>
        $""" AND (OLD."FoundationParkClearingKind" IS NULL OR OLD."FoundationParkClearingKind" = {kind})""";

    private static readonly string ParkedRetirementSql = """
        (OLD."Status" = 2 AND OLD."FoundationParkAt" IS NOT NULL AND OLD."FoundationTerminalRevision" IS NULL/*retired-clearing-kind*/
            AND NEW."Status" /*retired-status*/ AND NEW."FoundationTerminalRevision" = NEW."Revision" AND NEW."FoundationTerminalAt" IS NOT NULL
            AND NEW."FoundationParkAt" IS NULL AND NEW."FoundationParkRevision" IS NULL
            /*retire-kept*/ AND NOT EXISTS (SELECT 1 FROM "Messages" k WHERE k."Target" = NEW."Id" AND k."Partition" = NEW."Partition"
                AND k."FoundationKeptBy" IS NOT NULL))
        """;

    // The journal trigger admits a "terminated" entry on the parked root at its next revision.
    // A protected entry needs a set with Terminate-then-delete (terminated and kept) or retirement (a Delete's discard).
    private static string ParkedTerminatedJournal(KernelDb db) => """
        OR NEW."Entries" LIKE '{{"Outcome":"terminated",%' OR NEW."Entries" LIKE '{{"Outcome":"clearing",%'
        """ + (db.UsesRootTerminateThenDelete ? """ OR NEW."Entries" LIKE '{{"Outcome":"protected","Disposition":"terminated",%' """ : "")
        + (db.UsesRootRetirement ? """ OR NEW."Entries" LIKE '{{"Outcome":"protected","Disposition":"discarded",%' """ : "")
        + (db.UsesRootRetirement ? """ OR NEW."Entries" LIKE '{{"Outcome":"clearing-stopped",%' """ : "");

    // A composed set's refused entry pins the whole row but its revision, as format 22's refused-row rule does, at any status.
    // Each column of the set's Instances table is compared; the Park revision and the state wire exist only with their capability.
    private static string ParkedRefusalRow(KernelDb db)
    {
        const string columns = """
            ROW(_."Status", _."Retired", _."Suspended", _."State", _."StateVersion", _."FoundationHeader", _."Fault", _."History",
                _."Jobs", _."Children", _."Parent", _."FoundationParkAt" /*park-revision*/, _."FoundationTerminalRevision",
                _."FoundationTerminalAt", _."Model", _."Definition", _."NextJobGeneration", _."CustomHandles" /*wire*/ /*clearing*/)
            """;
        string Row(string side) => columns.Replace("_.", side + ".", StringComparison.Ordinal)
            .Replace("/*park-revision*/", db.RecordsRootParkRevision ? $""", {side}."FoundationParkRevision" """ : "", StringComparison.Ordinal)
            .Replace("/*wire*/", db.UsesRootStableBody ? $""", {side}."FoundationStateWire" """ : "", StringComparison.Ordinal)
            .Replace("/*clearing*/", $""", {side}."FoundationParkClearing", {side}."FoundationParkCleared" """ +
                $""", {side}."FoundationParkClearingKind" """, StringComparison.Ordinal);
        // The raw command is formatted, so the literal brace is doubled.
        return $$$"""
            AND NOT EXISTS (SELECT 1 FROM "Journal" j WHERE j."Partition" = NEW."Partition" AND j."Instance" = NEW."Id"
                AND j."Revision" = NEW."Revision" AND {{{RootOutcomeEntry}}} AND j."Entries" LIKE '{{"Outcome":"refused",%'
                AND {{{Row("NEW")}}} IS DISTINCT FROM {{{Row("OLD")}}})
            """;
    }

    // A refused or terminated entry commits only with the checkpoint write at its revision, as format 22's outcome constraint
    // requires; a lone entry would wedge the root. A terminated entry also needs the ended root with its Park mark cleared,
    // Cancelled, or Faulted for a Delete's discard (S5b-3b). Format 22 installs its own constraint, which also covers recovered entries.
    internal static Task InstallRootParkedOutcomeAsync(KernelDb db, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync("""
            CREATE INDEX IF NOT EXISTS "IX_FoundationRootJournal_Outcome" ON "Journal" ("Partition", "Instance", "Revision")
                WHERE {RootOutcomeEntry};
            CREATE OR REPLACE FUNCTION kernel_require_root_outcome_checkpoint() RETURNS trigger LANGUAGE plpgsql AS $fn$
            BEGIN
                IF EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = NEW."Instance" AND i."FoundationReference" IS NOT NULL
                    AND NOT (i."Partition" = NEW."Partition" AND i."Revision" = NEW."Revision"
                        AND /*outcome-checkpoint*/))
                THEN RAISE EXCEPTION 'An operator outcome entry requires the checkpoint write at its revision' USING ERRCODE = '23514'; END IF;
                RETURN NULL;
            END
            $fn$;
            DROP TRIGGER IF EXISTS kernel_require_root_outcome_checkpoint ON "Journal";
            CREATE CONSTRAINT TRIGGER kernel_require_root_outcome_checkpoint AFTER INSERT ON "Journal"
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.{RootOutcomeEntry})
                EXECUTE FUNCTION kernel_require_root_outcome_checkpoint();
            """.Replace("{RootOutcomeEntry}", RootOutcomeEntry, StringComparison.Ordinal)
            .Replace("/*outcome-checkpoint*/", RootParkedOutcomeCheckpoint + (db.UsesRootRetirement ? StoppedParkOutcomeCheckpoint : ""), StringComparison.Ordinal), token);

    // References i for the checkpoint and NEW for the inserted journal entry.
    private const string RootParkedOutcomeCheckpoint = """
        (NEW."Entries" NOT LIKE '{{"Outcome":"terminated",%' AND NEW."Entries" NOT LIKE '{{"Outcome":"protected",%'
                        OR (i."Status" = CASE WHEN NEW."Entries" LIKE '{{"Outcome":"protected","Disposition":"discarded",%' THEN 2 ELSE 3 END
                            AND NOT i."Retired" AND i."FoundationParkAt" IS NULL AND i."FoundationTerminalRevision" = NEW."Revision"))
                    AND (NEW."Entries" NOT LIKE '{{"Outcome":"clearing",%' OR i."FoundationParkClearing" IS NOT NULL)
        """;

    private static string ClearAttachedParkJobPin(KernelDb db, string column) => db.UsesRootChildren ? $"""
         OR (OLD."Status" = 2 AND NEW."Status" = 3 AND OLD."Parent" IS NOT NULL
            AND NEW."FoundationParkAt" IS NULL AND NEW."{column}" IS NULL AND NEW."Jobs" IS NULL)
        """ : "";

    private static readonly string SettledParkedChildJob = $$$"""
         AND (NEW."Entries" NOT LIKE '{{"Outcome":"terminated",%' OR i."Parent" IS NULL OR
            (i."FoundationParkJobResult" IS NULL AND i."FoundationParkLiveJob" IS NULL
                AND NOT EXISTS (SELECT 1 FROM "Messages" m WHERE m."Target" = i."Id" AND m."Partition" = i."Partition"
                    AND m."InboxScope" = {{{RootTimedJobScope}}})
                AND NOT EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p WHERE p."Actor" = i."Id")))
        """;

    private const string StoppedParkOutcomeCheckpoint = """
        AND (NEW."Entries" NOT LIKE '{{"Outcome":"clearing-stopped",%' OR
            i."Status" = 2 AND NOT i."Retired" AND i."FoundationParkAt" IS NOT NULL
            AND i."FoundationTerminalRevision" IS NULL AND i."FoundationParkClearing" IS NULL)
        """;

    // S5b-2: an open clearing on the parked root: the Terminate's operation and the rows cleared so far. Both are set only on a
    // Faulted row with its Park mark.
    internal static Task InstallRootParkClearingAsync(KernelDb db, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync($$"""
            ALTER TABLE "Instances" ADD COLUMN IF NOT EXISTS "FoundationParkClearing" text COLLATE "C",
                ADD COLUMN IF NOT EXISTS "FoundationParkClearingKind" text COLLATE "C",
                ADD COLUMN IF NOT EXISTS "FoundationParkCleared" bigint;
            ALTER TABLE "Instances" DROP CONSTRAINT IF EXISTS "CK_FoundationParkClearing";
            ALTER TABLE "Instances" ADD CONSTRAINT "CK_FoundationParkClearing" CHECK (("FoundationParkClearing" IS NULL) = ("FoundationParkCleared" IS NULL)
                AND ("FoundationParkClearing" IS NULL) = ("FoundationParkClearingKind" IS NULL)
                AND ("FoundationParkClearing" IS NULL OR "Status" = 2 AND "FoundationParkAt" IS NOT NULL AND "FoundationParkCleared" > 0
                    AND "FoundationParkClearingKind" IN ('{{Kinds.Terminate}}', '{{Kinds.Delete}}')));
            """, token);

    private sealed record LockedParkedRoot(long At, string Fault, byte[] StateDigest, byte[] HeaderDigest, int StateVersion, string? ClearingKind);
    private sealed record ParkedJobPins(string? Result, string? Live);

    private sealed record RootParkedRefusal(WorkerRoot Root, long Expected, Message Command, bool Suspended, long? ProtectionRefusals,
        FoundationSelfIssuer? Issue)
        : QualifiedRootCheckpoint(checked(Expected + 1))
    {
        internal bool Retries => ProtectionRefusals is not null;
        internal bool Stops => ProtectionRefusals >= FoundationRootParkFacts.MaxProtectionRefusals - 1;

        internal async Task<bool> MatchesProtectionRefusalsAsync(KernelDb db, CancellationToken token) =>
            !Retries || db.UsesRootRetirement &&
                await ReadParkProtectionRefusalsAsync(db, Root.Actor, Root.Partition, Command.Id, JournalRevision, token) == ProtectionRefusals;

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            if (!db.UsesRootParkedOperators) return false;
            if (db.UsesSqliteRootRuntime) return await BindSqliteParkedRefusalAsync(db, this, token);
            var locked = await db.Database.SqlQuery<LockedParkedRoot>($"""
                SELECT i."FoundationParkAt" AS "At", i."Fault", sha256(convert_to(i."State", 'UTF8')) AS "StateDigest",
                    sha256(convert_to(i."FoundationHeader", 'UTF8')) AS "HeaderDigest", i."StateVersion",
                    i."FoundationParkClearingKind" AS "ClearingKind"
                FROM "Instances" i JOIN "FoundationRootBirths" b
                    ON b."Actor" = i."Id" AND b."Partition" = i."Partition" AND b."Creation" = 1
                    AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference"
                WHERE i."Id" = {Root.Actor} AND i."Partition" = {Root.Partition} AND NOT i."Retired" AND i."Suspended" = {Suspended}
                    AND i."Status" = {(int)InstanceStatus.Faulted} AND i."Revision" = {Expected} AND i."FoundationParkAt" IS NOT NULL
                    AND i."Fault" IS NOT NULL AND i."FoundationTerminalRevision" IS NULL
                    AND i."FoundationTenant" = {Root.Tenant} AND i."FoundationReference" = {Root.Reference}
                    AND (NOT {Retries} OR i."FoundationParkClearing" = {Command.Id}
                        AND i."FoundationParkClearingKind" = {Command.Kind}
                        AND i."FoundationParkAt" = {Command.Operator?.RootParkMark?.At} AND i."FoundationParkRevision" = {Command.Operator?.RootParkMark?.Revision})
                FOR UPDATE OF i
                """).ToListAsync(token);
            if (locked is not [var prior] || !await MatchesProtectionRefusalsAsync(db, token)) return false;
            // Without Park arrivals, or while its Park is being cleared, the parked root withholds its ordinary inputs, so the
            // settled prefix is its operator rows. The envelope comparison binds a held command's exact reply address.
            if (!await SettleRootInputsAsync(db, Root.Reference, new(Root.Actor, 1), [Command.InboxKey], [Command], Issue,
                    suspended: !db.UsesRootParkArrivals || prior.ClearingKind is not null, token, includePrivateInputs: false, parked: true)) return false;
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Instances" SET "Revision" = {JournalRevision}, "FoundationWriteRevision" = {JournalRevision},
                    "FoundationParkClearing" = CASE WHEN {Stops} THEN NULL ELSE "FoundationParkClearing" END,
                    "FoundationParkClearingKind" = CASE WHEN {Stops} THEN NULL ELSE "FoundationParkClearingKind" END,
                    "FoundationParkCleared" = CASE WHEN {Stops} THEN NULL ELSE "FoundationParkCleared" END
                WHERE "Id" = {Root.Actor} AND "Partition" = {Root.Partition} AND "Revision" = {Expected}
                """, token) != 1) return false;
            await WriteRootListAsync(db, Root.Actor, null, token);
            if (ProtectionRefusals is { } refusals && !Stops)
            {
                // Retry the same last page after the backoff. The actor's kept rows never move on an unavailable result.
                var (id, header) = PostgresRootAdmission.ClearControl(Root.Reference, Command.Id, Command.Kind, Command.Operator!.RootParkMark!,
                    Command.Operator.RootParkWindow!.Value, Command.Operator.RootThenDelete);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "Messages" ("InboxScope", "Id", "Partition", "Target", "Kind", "Start", "Due", "KeepUntil", "Done", "Seen", "Attempts", "Trial")
                    VALUES ({InboxKey.FoundationOccurrenceScope}, {id}, {Root.Partition}, {Root.Actor}, {Command.Kind}, {header},
                        floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {ParkRetryDelay(refusals)},
                        floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {Command.Operator.RootParkWindow.Value}, false, 0, 0, 0)
                    """, token);
            }
            return await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "Instances" WHERE "Id" = {Root.Actor} AND "Partition" = {Root.Partition}
                        AND "Revision" = {JournalRevision} AND "FoundationWriteRevision" = {JournalRevision}
                        AND "Status" = {(int)InstanceStatus.Faulted} AND "Suspended" = {Suspended} AND "Fault" = {prior.Fault}
                        AND "FoundationParkAt" = {prior.At} AND "FoundationTerminalRevision" IS NULL AND "StateVersion" = {prior.StateVersion}
                        AND (NOT {Stops} OR "FoundationParkClearing" IS NULL AND "FoundationParkClearingKind" IS NULL AND "FoundationParkCleared" IS NULL)
                        AND sha256(convert_to("State", 'UTF8')) = {prior.StateDigest}
                        AND sha256(convert_to("FoundationHeader", 'UTF8')) = {prior.HeaderDigest})
                    AND (NOT {db.UsesRootParkInspection} OR EXISTS (SELECT 1 FROM "FoundationActorList"
                        WHERE "Tenant" = {Root.Tenant} AND "Reference" = {Root.Reference} AND "Status" = {(int)InstanceStatus.Faulted}
                            AND "ParkAt" = {prior.At} AND "ParkFault" = {prior.Fault}
                            AND "ParkResolution" IS NOT DISTINCT FROM {ParkResolutionFor(Stops ? null : prior.ClearingKind)}::text))
                AS "Value"
                """).SingleAsync(token);
        }
    }
    // One fenced commit: the next page of kept rows (all of them when they fit) is cleared as format 22 clears its fault input
    // (settled, no kept reason, no content, the ordinary window from now). The commit that leaves nothing kept ends the root
    // Cancelled and unsuspended with its terminal mark and without its Park mark; any other opens or advances the clearing
    // and inserts the next control. The Park, the clearing and the kept set must be the ones the command was decided on.
    private sealed record RootParkedTerminate(WorkerRoot Root, long Expected, Message Command, FoundationParkMark Mark, string KeptDigest,
        bool Suspended, string? Clearing, long Cleared, int Count, bool Ends) : QualifiedRootCheckpoint(checked(Expected + 1))
    {
        internal RootChildEffects? ChildEffects { get; init; }
        internal string? Children { get; init; }
        internal string? Jobs { get; init; }
        internal FoundationSelfIssuer? SelfIssuer { get; init; }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            if (!db.UsesRootParkedOperators) return false;
            if (db.UsesSqliteRootRuntime) return await BindSqliteParkedTerminateAsync(db, this, token);
            var parentTerminate = db.UsesRootChildren && IsRootChildTerminate(Command);
            var locked = await db.Database.SqlQuery<LockedParkedRoot>($"""
                SELECT i."FoundationParkAt" AS "At", i."Fault", sha256(convert_to(i."State", 'UTF8')) AS "StateDigest",
                    sha256(convert_to(i."FoundationHeader", 'UTF8')) AS "HeaderDigest", i."StateVersion",
                    i."FoundationParkClearingKind" AS "ClearingKind"
                FROM "Instances" i JOIN "FoundationRootBirths" b
                    ON b."Actor" = i."Id" AND b."Partition" = i."Partition" AND b."Creation" = 1
                    AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference"
                WHERE i."Id" = {Root.Actor} AND i."Partition" = {Root.Partition} AND NOT i."Retired" AND i."Suspended" = {Suspended}
                    AND i."Status" = {(int)InstanceStatus.Faulted} AND i."Revision" = {Expected} AND i."FoundationParkAt" = {Mark.At}
                    AND i."FoundationParkRevision" = {Mark.Revision} AND i."Fault" IS NOT NULL AND i."FoundationTerminalRevision" IS NULL
                    AND i."Jobs" IS NOT DISTINCT FROM {Jobs}::text AND i."Children" IS NOT DISTINCT FROM {Children}::text
                    AND i."CustomHandles" IS NULL
                    AND (NOT {parentTerminate} OR i."Parent" = {Command.Sender})
                    AND i."FoundationParkClearing" IS NOT DISTINCT FROM {Clearing}::text
                    AND ({Clearing}::text IS NULL OR i."FoundationParkClearingKind" = {Command.Kind})
                    AND coalesce(i."FoundationParkCleared", 0) = {Cleared}
                    AND i."FoundationTenant" = {Root.Tenant} AND i."FoundationReference" = {Root.Reference}
                FOR UPDATE OF i
                """).ToListAsync(token);
            if (locked is not [var prior]) return false;
            RecoverableRootJob? job = null;
            if (Ends && Jobs is not null)
            {
                var pins = await db.Database.SqlQuery<ParkedJobPins>($"""
                    SELECT "FoundationParkJobResult" AS "Result", "FoundationParkLiveJob" AS "Live"
                    FROM "Instances" WHERE "Id" = {Root.Actor} AND "Partition" = {Root.Partition}
                    """).SingleAsync(token);
                job = await ReadRecoverableRootJobAsync(db, Root.Actor, Root.Partition, Jobs, pins.Result, pins.Live, token);
                if (job is null) return false;
            }
            // Nothing is kept while a clearing is open, so a page reads and locks only its rows and one more; Open reads them all.
            var kept = await ReadKeptAsync(db, Root.Actor, Root.Partition, true, token, Clearing is null ? int.MaxValue : InMemoryStore.ParkPageLimit + 1);
            var page = kept.Take(PageLength(kept)).ToArray();
            // While a clearing is open the root receives only operator rows, so the settled prefix is its operator rows.
            // The digest refuses a row kept since the facts were read (M8): on one page the page count refuses it too, but on a
            // multi-page Open the page count stays the same, so the digest is the only check there.
            var persistedCommand = parentTerminate ? Command with { Operator = null } : Command;
            if (KeptSetDigest(kept) != KeptDigest || page.Length != Count || Ends != (page.Length == kept.Count) ||
                !await SettleRootInputsAsync(db, Root.Reference, new(Root.Actor, 1), [Command.InboxKey], [persistedCommand], SelfIssuer,
                    suspended: !db.UsesRootParkArrivals || prior.ClearingKind is not null, token, includePrivateInputs: false, parked: true)) return false;
            var window = Command.Operator!.RootParkWindow!.Value;
            if (!await PostgresParkCheckpointStatements.ClearParkRowsAsync(db, Root, page, window, token) ||
                Ends && !await AbandonParkPublicationsAsync(db, Root, token)) return false;
            var total = checked(Cleared + page.Length);
            // S5b-3b: a protected Delete's end keeps the row Faulted and its Suspended flag.
            var discards = Ends && Command.Kind == Kinds.Delete;
            var status = Ends && !discards ? InstanceStatus.Cancelled : InstanceStatus.Faulted;
            if (Ends && db.UsesRootChildren && !await ClearTerminalRootSelfAsync(db, new(Root.Actor, 1), Root.Partition,
                Expected, SelfIssuer, includeImmediate: false, token)) return false;
            FormattableString end = $"""
                UPDATE "Instances" SET "Revision" = {JournalRevision}, "FoundationWriteRevision" = {JournalRevision},
                    "Status" = {(int)status}, "Suspended" = {discards} AND "Suspended", "Children" = NULL, "Jobs" = NULL,
                    "FoundationParkAt" = NULL, "FoundationParkRevision" = NULL /*park-job-result*/,
                    "FoundationParkClearing" = NULL, "FoundationParkClearingKind" = NULL, "FoundationParkCleared" = NULL,
                    "FoundationTerminalRevision" = {JournalRevision},
                    "FoundationTerminalAt" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint
                WHERE "Id" = {Root.Actor} AND "Partition" = {Root.Partition} AND "Revision" = {Expected}
                    AND NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = {Root.Actor})
                """;
            FormattableString advance = $"""
                UPDATE "Instances" SET "Revision" = {JournalRevision}, "FoundationWriteRevision" = {JournalRevision},
                    "FoundationParkClearing" = {Command.Id}, "FoundationParkClearingKind" = {Command.Kind}, "FoundationParkCleared" = {total}
                WHERE "Id" = {Root.Actor} AND "Partition" = {Root.Partition} AND "Revision" = {Expected}
                """;
            if (await db.Database.ExecuteSqlInterpolatedAsync(Ends ? ClearParkJobPins(db, end, job is not null) : advance, token) != 1)
                return false;
            await WriteRootListAsync(db, Root.Actor, null, token);
            if (job is { } pinnedJob && (pinnedJob.Live is { } live
                ? !await DeleteRootTimedRowsAsync(db, new(Root.Actor, 1), live.Ids, token)
                : !await ClearConsumedRootJobAsync(db, Root.Actor, Root.Partition, pinnedJob.ConsumedId, token))) return false;
            // An Open withholds the root's inputs until the end: one the owner read ahead is marked unseen, and the owner forgets
            // its copy by the same predicate (Worker), so the next poll reads it again under the clearing's filter.
            if (Clearing is null && !Ends && ClearsParkInPages(db))
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "Messages" SET "Seen" = 0, "Trial" = 0
                    WHERE "Target" = {Root.Actor} AND "Partition" = {Root.Partition}
                        AND "EventMatch" IS NULL AND NOT "Done"
                        AND ("InboxScope" IN ({RootSelfScope}, {RootJobScope}, {RootTimedJobScope})
                            OR "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "Id" NOT LIKE 'operator/%')
                    """, token);
            if (!Ends)
            {
                // The next control, bound to the command's kind, operation and Park mark, clears the next page.
                var (id, header) = PostgresRootAdmission.ClearControl(Root.Reference, Command.Id, Command.Kind, Mark, window,
                    Command.Operator.RootThenDelete);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "Messages" ("InboxScope", "Id", "Partition", "Target", "Kind", "Start", "Due", "KeepUntil", "Done", "Seen", "Attempts", "Trial")
                    VALUES ({InboxKey.FoundationOccurrenceScope}, {id}, {Root.Partition}, {Root.Actor}, {Command.Kind}, {header}, 0,
                        floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {window}, false, 0, 0, 0)
                    """, token);
            }
            if (!await PostgresParkCheckpointStatements.VerifyClearedParkRowsAsync(db, Root, page, window, token) ||
                ChildEffects is not null && !await ChildEffects.BindAsync(db, Root.Tenant, token)) return false;
            return await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "Instances" WHERE "Id" = {Root.Actor} AND "Partition" = {Root.Partition}
                        AND "Revision" = {JournalRevision} AND "FoundationWriteRevision" = {JournalRevision}
                        AND "Status" = {(int)status} AND "Suspended" = {(!Ends || discards) && Suspended}
                        AND "Fault" = {prior.Fault} AND "FoundationParkAt" IS NOT DISTINCT FROM {(Ends ? null : Mark.At)}::bigint
                        AND "FoundationParkRevision" IS NOT DISTINCT FROM {(Ends ? null : Mark.Revision)}::bigint
                        AND "FoundationParkClearing" IS NOT DISTINCT FROM {(Ends ? null : Command.Id)}::text
                        AND "FoundationParkClearingKind" IS NOT DISTINCT FROM {(Ends ? null : Command.Kind)}::text
                        AND "FoundationParkCleared" IS NOT DISTINCT FROM {(Ends ? null : total)}::bigint
                        AND "FoundationTerminalRevision" IS NOT DISTINCT FROM {(Ends ? JournalRevision : null)}::bigint
                        AND "StateVersion" = {prior.StateVersion} AND sha256(convert_to("State", 'UTF8')) = {prior.StateDigest}
                        AND sha256(convert_to("FoundationHeader", 'UTF8')) = {prior.HeaderDigest})
                    AND (NOT {db.UsesRootParkInspection} OR EXISTS (SELECT 1 FROM "FoundationActorList"
                        WHERE "Tenant" = {Root.Tenant} AND "Reference" = {Root.Reference}
                            AND "Status" = {(int)status}
                            AND "ParkResolution" IS NOT DISTINCT FROM {ParkResolutionFor(Ends ? null : Command.Kind)}::text
                            AND ("ParkAt" IS NULL) = {Ends} AND ("EndedAt" IS NOT NULL) = {Ends}))
                AS "Value"
                """).SingleAsync(token);
        }
    }
}
