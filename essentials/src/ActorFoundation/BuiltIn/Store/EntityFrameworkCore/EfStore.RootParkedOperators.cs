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
        sql = ParkCheckpointStatements.For(db).WithOutcomePrefixes(sql);
        return db.Database.SqlQueryRaw<long>(sql, actor, partition, before, operation).SingleAsync(token);
    }

    private static string MatchesParkProtectionRefusal(KernelDb db, string operation)
    {
        var fields = RootDefinitionStatements.For(db).RefusalFields(operation);
        return $$$"""
            CASE WHEN r."Entries" LIKE '{{"Outcome":"refused",%' AND {{{ValidParkOutcomeJson(db, "r")}}}
                THEN {{{fields}}} ELSE false END
            """;
    }

    // The outcome prefix indexes a journal entry. Its JSON must also decode before it can count as a refusal.
    private static string ValidParkOutcomeJson(KernelDb db, string journal) => RootDefinitionStatements.For(db).ValidOutcomeJson(journal);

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
            var pagesJobs = !cascade.Entries.Jobs.IsEmpty && _ordinaryRoots?.UsesWorkerAssignments == true;
            if (!cascade.Entries.Children.IsEmpty)
                effects = WithPendingChildCascade(root, row, current, cascade, effects, pagesJobs);
            else if (current.Children is not null) throw RootShape();
            if (pagesJobs)
                effects = WithPagedRootJobs(root, row, cascade.Entries, effects);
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

    // A refused or terminated entry commits only with the checkpoint write at its revision, because a lone entry would wedge the
    // root. The prepare methods above compare the entry with the command, and the checkpoint's update must count in its transaction.
    internal static Task InstallRootParkedOutcomeAsync(KernelDb db, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync("""
            CREATE INDEX IF NOT EXISTS "IX_FoundationRootJournal_Outcome" ON "Journal" ("Partition", "Instance", "Revision")
                WHERE {RootOutcomeEntry};
            """.Replace("{RootOutcomeEntry}", RootOutcomeEntry, StringComparison.Ordinal), token);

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

    internal sealed record LockedParkedRoot(long At, string Fault, byte[] StateDigest, byte[] HeaderDigest, int StateVersion, string? ClearingKind);
    internal sealed record ParkedJobPins(string? Result, string? Live);

    internal sealed record RootParkedRefusal(WorkerRoot Root, long Expected, Message Command, bool Suspended, long? ProtectionRefusals,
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
            return await ParkCheckpointStatements.For(db).BindParkedRefusalAsync(db, this, token);
        }
    }
    // One fenced commit: the next page of kept rows (all of them when they fit) is cleared as format 22 clears its fault input
    // (settled, no kept reason, no content, the ordinary window from now). The commit that leaves nothing kept ends the root
    // Cancelled and unsuspended with its terminal mark and without its Park mark; any other opens or advances the clearing
    // and inserts the next control. The Park, the clearing and the kept set must be the ones the command was decided on.
    internal sealed record RootParkedTerminate(WorkerRoot Root, long Expected, Message Command, FoundationParkMark Mark, string KeptDigest,
        bool Suspended, string? Clearing, long Cleared, int Count, bool Ends) : QualifiedRootCheckpoint(checked(Expected + 1))
    {
        internal RootChildEffects? ChildEffects { get; init; }
        internal string? Children { get; init; }
        internal string? Jobs { get; init; }
        internal FoundationSelfIssuer? SelfIssuer { get; init; }

        internal bool BindParkJobPage(RecoverableRootJob? pinnedJob, out RootChildEffects? effects)
        {
            effects = ChildEffects;
            if (effects is not { JobPage: { } page }) return true;
            // The Park writer settles a consumed pin. It still takes one logical position, the first, in the first cascade page.
            var jobs = (effects.Cascade?.Jobs?.Entries ?? page.Jobs).ToLookup(job => JobResultId(Root.Actor, job) == pinnedJob?.ConsumedId);
            var (consumed, running) = (jobs[true].ToArray(), jobs[false].ToList());
            if (running.Count == 0)
            {
                effects = effects with { JobPage = null };
                return true;
            }
            if (pinnedJob?.Live is not { } live || ReadParkedMembership(live.Proof, Root.Actor, running) is not { } members)
                return false;
            var count = page.Jobs.Length - consumed.Length;
            if (effects.Cascade is { Jobs: { } pending } cascade && members.Length > count)
                effects = effects with { Cascade = cascade with { Jobs = pending with
                    { Entries = [.. consumed, .. running], ParkedSuffix = Json.Write(members[count..]) } } };
            effects = effects with { JobPage = page with { Jobs = [.. running.Take(count)], ProtectedMembers = members[..count] } };
            return true;
        }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            if (!db.UsesRootParkedOperators) return false;
            return await ParkCheckpointStatements.For(db).BindParkedTerminateAsync(db, this, token);
        }
    }
}
