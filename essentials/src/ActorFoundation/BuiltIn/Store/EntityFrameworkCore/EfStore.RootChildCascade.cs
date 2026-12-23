using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal const string RootChildCascadeWire = "!kernel-child-cascade/1";
    internal static readonly string RootChildCascadeRow =
        FormattableString.Invariant($"""(m."InboxScope" = {InboxKey.FoundationOccurrenceScope} AND m."Start" = '{RootChildCascadeWire}')""");
    internal static readonly string RootChildCascadePollFilter = $"""
        AND ({RootChildCascadeRow} OR NOT EXISTS (
            SELECT 1 FROM "FoundationRootChildCascades" children WHERE children."Reference" = b."Reference"))
        """;
    private static readonly string RootChildPriorityPoll = $"""
        {RootChildCascadeRow} OR EXISTS (SELECT 1 FROM "Instances" child
            WHERE child."Id" = m."Target" AND child."Partition" = m."Partition" AND child."Suspended"
            AND {RootChildTerminatePredicate("m", "child")}) OR
        """;
    internal sealed record RootCascadeJobs(string Model, JobRegistration[] Entries)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? ParkedSuffix { get; init; }
    }
    internal sealed record RootCascadeJobPage(WorkerRoot Parent, string Model, JobRegistration[] Jobs, bool CompletesJobs,
        ParkedTimedJob[]? ProtectedMembers = null);
    private sealed record CascadeAssignment(long Generation, string JobKey, long? ReceiptUntil);
    internal sealed record RootChildCascade(WorkerRoot Parent, long Revision, int Cursor, CreationAddress[] Children,
        RootCascadeJobs? Jobs = null);

    internal static RootChildEffects WithPendingChildCascade(WorkerRoot root, InstanceRow next, RootImage current,
        CascadeCommit cascade, RootChildEffects? effects, bool pagesJobs = false)
    {
        if (effects is null || !ChildRegistry.Read(current.Children).SequenceEqual(cascade.Entries.Children)) throw RootShape();
        if (pagesJobs) return effects;
        var dispatched = Math.Min(cascade.Entries.Children.Length, CascadeProtocol.PageLimit - cascade.Entries.Jobs.Length);
        return dispatched == cascade.Entries.Children.Length
            ? effects : effects with { Cascade = new(root, next.Revision, dispatched, cascade.Entries.Children.ToArray()) };
    }

    /// <summary>
    /// The cascade of a root's own Cancelled end (#6923). Its children are, in order, the stored registry without the
    /// children whose final notice this commit consumes, and its first page terminates exactly the head of that list.
    /// An operator's Terminate consumes no notice, so <see cref="WithPendingChildCascade"/> keeps the whole registry.
    /// </summary>
    internal static RootChildEffects? WithSettledChildCascade(WorkerRoot root, InstanceRow next, string? stored,
        IReadOnlyList<Message> consumed, CascadeCommit? cascade, RootChildEffects? effects, Func<string, string>? handle,
        bool pagesJobs = false)
    {
        var notices = consumed.Where(input => input.FoundationRootChildNotice && input.SenderCreation == 1);
        var residual = ChildRegistry.Residual(stored, notices, root.Actor, 1);
        var terminates = effects?.Inputs.Where(input => input.CascadeOrigin).ToArray() ?? [];
        if (cascade is not { Input: null, Entries.Children.IsEmpty: false })
            return residual.Count == 0 && terminates.Length == 0 && effects?.Cascade is null ? effects : throw RootShape();
        if (effects is null || handle is null || !residual.SequenceEqual(cascade.Entries.Children) ||
            residual.Any(child => child.Creation != 1)) throw RootShape();

        if (pagesJobs) return effects;
        var page = CascadeProtocol.Page(next, cascade.Entries, 0, next.Revision);
        var expected = page.Sent.Where(message => message.Kind == Kinds.Terminate).ToArray();
        var dispatched = Math.Min(residual.Count, CascadeProtocol.PageLimit - cascade.Entries.Jobs.Length);
        if (expected.Length != Math.Max(dispatched, 0) || terminates.Length != expected.Length) throw RootShape();
        for (var index = 0; index < expected.Length; index++)
            if (expected[index].Target.Id != residual[index].Id || terminates[index].Target.Id != residual[index].Id ||
                terminates[index].Id != handle("cascade:" + expected[index].Id)) throw RootShape();
        return dispatched == residual.Count
            ? effects : effects with { Cascade = new(root, next.Revision, dispatched, [.. residual]) };
    }

    /// <summary>The live child occurrences a turn consumes, decoded from their stored rows; null when one of them is gone.</summary>
    private async Task<Message[]?> ReadConsumedChildInputsAsync(WorkerRoot root, IReadOnlyList<InboxKey> consumed, KernelDb? pinnedScope,
        CancellationToken token)
    {
        var ids = consumed.Where(key => IsChildOccurrence(root, key)).Select(key => key.Id).Distinct().ToArray();
        await using var owned = pinnedScope is null ? create() : null;
        var db = pinnedScope ?? owned!;
        var messages = RootSelfIssuer is not null ? RootWorkerStatements.For(db).TurnInputs(db) : db.Messages;
        var rows = await messages.AsNoTracking().Where(m => m.Target == root.Actor && m.Partition == root.Partition &&
            m.InboxScope == InboxKey.FoundationOccurrenceScope && m.EventMatch == null && ids.Contains(m.Id) && !m.Done)
            .OrderBy(m => m.Seq).ToListAsync(token);
        return rows.Count == ids.Length
            ? [.. rows.Select(record => DecodeRootInput(db, record, root.Reference, RootSelfIssuer, RootJobsEnabled))] : null;
    }

    // A worker-assignment store counts one logical job per entry, independent of how many physical rows represent it.
    // Legacy profiles continue to use the child-only progression.
    private RootChildEffects WithPagedRootJobs(WorkerRoot root, InstanceRow next, CascadeRegistry registry, RootChildEffects? effects)
    {
        if (effects is null || _rootChildMessageHandle is not { } handle) throw RootShape();
        var page = CascadeProtocol.Page(next, registry, 0, next.Revision);
        var expected = page.Sent.Where(message => message.CascadeOrigin)
            .Select(message => (message.Target, message.TargetCreation, Id: handle("cascade:" + message.Id)));
        if (!expected.SequenceEqual(effects.Inputs.Where(message => message.CascadeOrigin)
            .Select(message => (message.Target, message.TargetCreation, message.Id))))
            throw RootShape();
        return effects with
        {
            JobPage = new(root, next.Model, [.. page.Jobs], page.Jobs.Count == registry.Jobs.Length),
            Cascade = page.Next is not { } pending ? null :
                new(root, next.Revision, pending.Cursor, [.. registry.Children], new(next.Model, [.. registry.Jobs]))
        };
    }

    private static async Task<bool> DischargeRootJobPageAsync(KernelDb db, RootCascadeJobPage page, CancellationToken token)
    {
        if (!db.UsesRootWorkerAssignments || page.Jobs.Length > CascadeProtocol.PageLimit) return false;
        var parent = page.Parent;
        var actor = new CreationAddress(parent.Actor, 1);
        if (page.ProtectedMembers is { } members && members.Length != page.Jobs.Length) return false;
        var entries = page.Jobs.Select((job, index) =>
            (Job: job, Member: page.ProtectedMembers?[index] ?? JobMembership(parent.Actor, job, paired: true))).ToArray();
        var candidates = entries.SelectMany(entry => new[] { entry.Member.Ticket!, entry.Member.Deadline!, entry.Member.Result }).ToArray();
        var postgres = db.Database.IsNpgsql();
        var memberIds = postgres ? """ "Id" = ANY({2}) """ : """ "Id" IN (SELECT value FROM json_each({2})) """;
        FormattableString read = FormattableStringFactory.Create("""
            SELECT m.* FROM "Messages" m WHERE m."Target" = {0} AND m."Partition" = {1} AND /*live*/ AND /*ids*/ /*protected*/
            ORDER BY m."Seq"
            """.Replace("/*live*/", IsLiveRootJob("m."), StringComparison.Ordinal).Replace("/*ids*/", memberIds, StringComparison.Ordinal)
                 .Replace("/*protected*/", page.ProtectedMembers is null ? "" : " AND " + ReferencesLiveJob("m", sameActor: true), StringComparison.Ordinal) +
            (postgres ? " FOR UPDATE" : ""), actor.Id, parent.Partition, postgres ? (object)candidates : Json.Write(candidates));
        var rows = await db.Messages.FromSqlInterpolated(read).AsNoTracking().ToArrayAsync(token);
        var byGeneration = rows.ToLookup(row => row.JobGeneration);
        if (entries.Any(entry => !TryReadParkedMember(byGeneration[entry.Job.Generation].ToArray(), parent.Actor, page.Model,
                entry.Job, entry.Member)))
            return false;
        var expected = page.Jobs.ToDictionary(job => job.Generation, job =>
            (Key: DurableKeyJson.Write(job.Key), HasTicket: byGeneration[job.Generation].Count() == 2));
        var pendingCount = expected.Values.Count(entry => entry.HasTicket);
        var scoped = """
            "Tenant" = {0} AND "Partition" = {1} AND "Actor" = {2} AND "Creation" = {3}
            """;
        var generations = expected.Keys.ToArray();
        var membership = postgres ? """ "Generation" = ANY({4}) """
            : """ "Generation" IN (SELECT value FROM json_each({4})) """;
        object[] args = [parent.Tenant, parent.Partition, parent.Actor, actor.Creation,
            postgres ? (object)generations : Json.Write(generations)];
        var assignments = await db.Database.SqlQuery<CascadeAssignment>(FormattableStringFactory.Create("""
            SELECT "Generation", "JobKey", "ReceiptUntil" FROM "FoundationWorkerAssignments" WHERE
            """ + " " + scoped + " AND " + membership + (postgres ? " FOR UPDATE" : ""), args)).ToArrayAsync(token);
        // A live pair still owns its admission. A recorded result can retain an exact receipt, or have no
        // assignment after a timeout or receipt expiry. An unreceipted assignment cannot outlive a recorded result.
        if (assignments.Count(row => row.ReceiptUntil is null) != pendingCount ||
            assignments.Any(row => expected[row.Generation] != (row.JobKey, row.ReceiptUntil is null)))
            return false;

        if (!await DeleteRootTimedRowsAsync(db, actor, rows.Select(row => row.Id).ToArray(), token)) return false;
        var deleted = await db.Database.ExecuteSqlInterpolatedAsync(FormattableStringFactory.Create("""
            DELETE FROM "FoundationWorkerAssignments" WHERE
            """ + " " + scoped + " AND " + membership + """ AND "ReceiptUntil" IS NULL""", args), token);
        if (deleted != pendingCount) return false;
        if (!page.CompletesJobs) return true;
        return !await db.Messages.AnyAsync(row => row.Target == actor.Id && row.Partition == parent.Partition &&
            row.InboxScope == RootTimedJobScope && !row.Done, token) &&
            !await db.Database.SqlQuery<bool>(FormattableStringFactory.Create("""
                SELECT EXISTS (SELECT 1 FROM "FoundationWorkerAssignments" WHERE
                """ + " " + scoped + """ AND "ReceiptUntil" IS NULL) AS "Value" """, args[..4])).SingleAsync(token);
    }

    // A terminal Park may leave work only in the exact next job-first page. The protected suffix records
    // the authenticated Park members, so the journal guard can check both identity and physical protection.
    private static string ProtectedParkCascadeSuffix(KernelDb db)
    {
        var postgres = db.Database.IsNpgsql();
        var members = postgres
            ? """jsonb_array_elements(CAST(c."Jobs" ->> 'ParkedSuffix' AS jsonb)) WITH ORDINALITY AS j(value, ordinal)"""
            : """json_each(json_extract(c."Jobs", '$.ParkedSuffix')) AS j""";
        var entries = postgres
            ? """jsonb_array_elements(c."Jobs" -> 'Entries') WITH ORDINALITY AS e(value, ordinal)"""
            : """json_each(c."Jobs", '$.Entries') AS e""";
        var length = postgres ? """jsonb_array_length(c."Jobs" -> 'Entries')""" : """json_array_length(c."Jobs", '$.Entries')""";
        var ordinal = postgres ? "ordinal" : "key";
        var belongs = $"""m."Target" = i."Id" AND m."Partition" = i."Partition" AND m."InboxScope" = {RootTimedJobScope}""";
        var exact = $"""{IsLiveRootJob("m.")} AND {ValidLiveRootJob("m.")} AND {ReferencesLiveJob("m", sameActor: true)}""";
        var matches = $"""
            m."JobGeneration" = {MemberGeneration(postgres)} AND (
                (m."Kind" = '{Kinds.Job}' AND m."Due" = 0 AND m."Id" = j.value ->> 'Ticket') OR
                (m."Kind" = '{Kinds.JobDeadline}' AND m."Due" > 0 AND m."Id" = j.value ->> 'Deadline') OR
                (m."Kind" = '{Kinds.JobFinished}' AND m."Due" = 0 AND m."Id" = j.value ->> 'Result'))
            """;
        return $"""
            EXISTS (SELECT 1 FROM "FoundationRootChildCascades" c
                WHERE c."Reference" = i."FoundationReference" AND c."Revision" = i."FoundationTerminalRevision"
                    AND c."Cursor" = {CascadeProtocol.PageLimit} AND {length} > c."Cursor"
                    AND (SELECT count(*) FROM {members}) = {length} - c."Cursor"
                    AND EXISTS (SELECT 1 FROM "Messages" ctl
                        WHERE ctl."Id" = c."Reference" || '/child/cascade/' || CAST(c."Revision" AS text) || '.' || CAST(c."Cursor" AS text)
                            AND ctl."Partition" = i."Partition" AND ctl."Target" = i."Id" AND ctl."Sender" = i."Id"
                            AND ctl."InboxScope" = {InboxKey.FoundationOccurrenceScope} AND ctl."Kind" = '{Kinds.Cascade}'
                            AND ctl."Start" = '{RootChildCascadeWire}' AND ctl."Due" = 0 AND ctl."JobGeneration" = 0
                            AND ctl."EventMatch" IS NULL AND ctl."Payload" IS NULL AND ctl."ReplyTo" IS NULL
                            AND ctl."KeepUntil" IS NULL AND NOT ctl."Done")
                    AND NOT EXISTS (SELECT 1 FROM {members}
                        WHERE NOT EXISTS (SELECT 1 FROM {entries}
                                WHERE e.{ordinal} = c."Cursor" + j.{ordinal}
                                    AND e.value ->> 'Generation' = j.value ->> 'Generation')
                            OR (SELECT ((count(*) = 1 AND max(CASE WHEN m."Kind" = '{Kinds.JobFinished}' THEN 1 ELSE 0 END) = 1)
                                OR (count(*) = 2 AND max(CASE WHEN m."Kind" = '{Kinds.JobDeadline}' THEN m."Seq" END)
                                    < max(CASE WHEN m."Kind" = '{Kinds.Job}' THEN m."Seq" END)))
                                FROM "Messages" m WHERE {belongs} AND {exact} AND ({matches})) IS NOT TRUE)
                    AND NOT EXISTS (SELECT 1 FROM "Messages" m WHERE {belongs}
                        AND NOT EXISTS (SELECT 1 FROM {members} WHERE {exact} AND ({matches})))
                    AND NOT EXISTS (SELECT 1 FROM "FoundationProtectedTimedJobs" p WHERE p."Actor" = i."Id"
                        AND NOT EXISTS (SELECT 1 FROM "Messages" m WHERE {belongs}
                            AND m."Id" = p."Id" AND m."InboxScope" = p."InboxScope")))
            """;
    }

    internal const string SqliteWorkerChildCascadeColumns = """
        "Reference" TEXT NOT NULL PRIMARY KEY REFERENCES "FoundationRootBirths" ("Reference"),
        "Revision" INTEGER NOT NULL CHECK ("Revision" > 0),
        "Cursor" INTEGER NOT NULL CHECK ("Cursor" > 0),
        "Children" TEXT NOT NULL CHECK (json_valid("Children") AND json_type("Children") = 'array'),
        "Jobs" TEXT CHECK ("Jobs" IS NULL OR json_valid("Jobs") AND coalesce(json_array_length("Jobs", '$.Entries') > 0, false)),
        CHECK ("Cursor" < json_array_length("Children") + coalesce(json_array_length("Jobs", '$.Entries'), 0))
        """;

    internal static Task InstallRootChildCascadeAsync(KernelDb db, CancellationToken token) =>
        db.UsesRootWorkerAssignments
            ? db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "FoundationRootChildCascades" (
                    "Reference" text COLLATE "C" PRIMARY KEY REFERENCES "FoundationRootBirths" ("Reference"),
                    "Revision" bigint NOT NULL CHECK ("Revision" > 0),
                    "Cursor" integer NOT NULL CHECK ("Cursor" > 0),
                    "Children" jsonb NOT NULL,
                    "Jobs" jsonb CHECK ("Jobs" IS NULL OR coalesce(jsonb_array_length("Jobs"->'Entries') > 0, false)),
                    CHECK ("Cursor" < jsonb_array_length("Children") + coalesce(jsonb_array_length("Jobs"->'Entries'), 0)));
                """, token)
            : InstallLegacyRootChildCascadeAsync(db, token);

    private static Task InstallLegacyRootChildCascadeAsync(KernelDb db, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "FoundationRootChildCascades" (
                "Reference" text COLLATE "C" PRIMARY KEY REFERENCES "FoundationRootBirths" ("Reference"),
                "Revision" bigint NOT NULL CHECK ("Revision" > 0),
                "Cursor" integer NOT NULL CHECK ("Cursor" > 0),
                "Children" jsonb NOT NULL CHECK ("Cursor" < jsonb_array_length("Children")));
            """, token);

    internal static string ChildCascadePrefix(string reference) => reference + "/child/cascade/";

    private static string ChildCascadeKey(string reference, long revision, int cursor) =>
        ChildCascadePrefix(reference) + FormattableString.Invariant($"{revision}.{cursor}");

    private static Message DecodeChildCascadeControl(MessageEntity row, string reference)
    {
        if (row.Kind != Kinds.Cascade || row.Sender != row.Target || row.InboxScope != InboxKey.FoundationOccurrenceScope ||
            !row.Id.StartsWith(ChildCascadePrefix(reference), StringComparison.Ordinal) || row.Due != 0 ||
            row.Payload is not null || row.KeepUntil is not null || row.ReplyTo is not null || row.JobGeneration != 0)
            throw new StoreException(Failure.Definite, "Invalid PostgreSQL child cascade control.");
        return new Message(row.Id, new(row.Target), Kinds.Cascade, Sender: row.Sender, TargetCreation: 1, SenderCreation: 1)
            .WithInboxScope(InboxKey.FoundationOccurrenceScope);
    }

    private static async Task<bool> OpenRootChildCascadeAsync(KernelDb db, RootChildCascade cascade, CancellationToken token)
    {
        return await RootChildStatements.For(db).OpenCascadeAsync(db, cascade.Parent.Reference, cascade.Revision, cascade.Cursor,
                Json.Write(cascade.Children), cascade.Jobs is { } jobs ? Json.Write(jobs) : null, token) == 1 &&
            await EnqueueRootChildCascadeAsync(db, cascade.Parent, cascade.Revision, cascade.Cursor, token);
    }

    private static async Task<bool> EnqueueRootChildCascadeAsync(KernelDb db, WorkerRoot parent, long revision, int cursor,
        CancellationToken token)
    {
        return await RootChildStatements.For(db).EnqueueCascadeAsync(db, parent, ChildCascadeKey(parent.Reference, revision, cursor),
            token) == 1;
    }

    internal static async Task<bool> DrainRootChildCascadeAsync(KernelDb db, WorkerRoot parent, IReadOnlyList<InboxKey> keys,
        Func<string, CreationAddress, string>? reference, Func<string, string>? handle, long terminalRevision, CancellationToken token)
    {
        var controls = keys.Where(key => key.Scope == InboxKey.FoundationOccurrenceScope &&
            key.Id.StartsWith(ChildCascadePrefix(parent.Reference), StringComparison.Ordinal)).ToArray();
        if (controls.Length == 0) return true;
        if (controls is not [var control] || reference is null || handle is null) return false;
        var statements = RootChildStatements.For(db);
        var pending = await statements.ReadCascadeAsync(db, parent.Reference, token);
        if (pending is null || control.Id != ChildCascadeKey(parent.Reference, pending.Revision, pending.Cursor)) return false;
        var children = Json.Read<CreationAddress[]>(pending.Children);
        var jobs = pending.Jobs is null ? null : Json.Read<RootCascadeJobs>(pending.Jobs);
        var jobCount = jobs?.Entries.Length ?? 0;
        var total = checked(jobCount + children.Length);
        if (pending.Cursor <= 0 || pending.Cursor >= total ||
            jobs is not null && (pending.Revision != terminalRevision || pending.Cursor % CascadeProtocol.PageLimit != 0 || jobCount == 0))
            return false;

        var count = Math.Min(CascadeProtocol.PageLimit, total - pending.Cursor);
        var jobsOnPage = Math.Clamp(jobCount - pending.Cursor, 0, count);
        ParkedTimedJob[]? protectedPage = null;
        if (jobs?.ParkedSuffix is { } parked)
        {
            var first = CascadeProtocol.PageLimit;
            if (jobCount <= first || pending.Cursor < first ||
                ReadParkedMembership(parked, parent.Actor, jobs.Entries.Skip(first).ToList()) is not { } protectedSuffix)
                return false;
            if (jobsOnPage > 0) protectedPage = protectedSuffix.AsSpan(pending.Cursor - first, jobsOnPage).ToArray();
        }
        if (jobsOnPage > 0 && !await DischargeRootJobPageAsync(db,
            new(parent, jobs!.Model, jobs.Entries.AsSpan(pending.Cursor, jobsOnPage).ToArray(),
                pending.Cursor + jobsOnPage == jobCount, protectedPage),
            token))
            return false;

        var page = new Message[count - jobsOnPage];
        var origin = CreationProtocol.Origin(parent.Actor, 1);
        var firstChild = pending.Cursor + jobsOnPage;
        for (var index = 0; index < page.Length; index++)
        {
            var ordinal = firstChild + index;
            var child = children[ordinal - jobCount];
            if (child.Creation != 1) return false;
            var id = handle(FormattableString.Invariant($"cascade:{origin}#cascade-child:{pending.Revision}:{ordinal}"));
            page[index] = new Message(id, new(child.Id), Kinds.Terminate, Sender: parent.Actor, TargetCreation: 1, SenderCreation: 1)
                { StorageId = ChildOccurrence(reference(parent.Tenant, child), id) };
        }
        await BindRootChildInputsAsync(db, parent.Tenant, page, token);

        var cursor = pending.Cursor + count;
        if (cursor == total)
            return await statements.DeleteCascadeAsync(db, parent.Reference, pending.Revision, pending.Cursor, token) == 1;
        return await statements.AdvanceCascadeAsync(db, parent.Reference, pending.Revision, pending.Cursor, cursor, token) == 1 &&
            await EnqueueRootChildCascadeAsync(db, parent, pending.Revision, cursor, token);
    }
}
