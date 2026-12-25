using Kernel.Foundation.Hosting;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private sealed record SqliteKeptEnvelope(string Id, long InboxScope, long Seq, short KeptBy, long Bytes, long TotalRows,
        string? Kind, string? Header, string? Payload, long? Due, string? ReplyTo, long? KeepUntil, long? JobGeneration, string? Sender);

    internal sealed record SqliteKeptRow(string Id, long Scope, KeptRow Facts);

    internal static Task<ParkMarkRow?> ReadSqliteParkMarkAsync(KernelDb db, string actor, int partition, CancellationToken token,
        bool endsAttachedChild = false) =>
        db.Database.SqlQuery<ParkMarkRow>(SelectParkJobPins($"""
            SELECT i."ParkAt" AS "At", i."ParkRevision" AS "Revision",
                ((i."Jobs" IS NOT NULL OR i."Children" IS NOT NULL) AND NOT ({endsAttachedChild} AND i."Parent" IS NOT NULL
                    AND (i."Jobs" IS NULL OR /*park-job-result*/ IS NOT NULL OR /*park-live-job*/ IS NOT NULL))
                    OR i."CustomHandles" IS NOT NULL OR EXISTS (
                    SELECT 1 FROM "elsa_engine_subscription" s WHERE s."Actor" = i."Id" AND s."Partition" = i."Partition")) AS "Outstanding",
                EXISTS (SELECT 1 FROM "elsa_engine_message" m WHERE m."Target" = i."Id" AND m."Partition" = i."Partition"
                    AND NOT m."Done" AND (m."InboxScope" <> {InboxKey.FoundationOccurrenceScope}
                        OR m."KeepUntil" IS NULL OR m."EventMatch" IS NOT NULL)) AS "Residue",
                i."ParkClearing" AS "Clearing", i."ParkCleared" AS "Cleared", i."Jobs",
                /*park-job-result*/ AS "ParkJobResult", /*park-live-job*/ AS "ParkLiveJob"
            FROM "elsa_engine_actor" i WHERE i."Id" = {actor} AND i."Partition" = {partition} AND NOT i."Retired"
            """)).SingleOrDefaultAsync(token);

    internal static async Task<List<SqliteKeptRow>> ReadSqliteKeptAsync(KernelDb db, string actor, int partition, bool opening, CancellationToken token,
        bool omitPinnedJob = false)
    {
        var kept = new List<SqliteKeptRow>();
        // Quote up to one full page and a sentinel using stored lengths. The join opens only the quoted envelopes, including a
        // singleton larger than the byte allowance so it can make progress. Count all retained identities at Open.
        // Materialize scalar lengths before the window runs, so it does not buffer the original envelope columns.
        var envelopes = db.Database.SqlQuery<SqliteKeptEnvelope>(WithParkInputScopeParameters($"""
            WITH total AS (
                SELECT CASE WHEN {opening} THEN (SELECT count(*) FROM "elsa_engine_message" m
                    WHERE m."Target" = {actor} AND m."Partition" = {partition} AND m."EventMatch" IS NULL
                        AND m."Done" AND m."KeptBy" IS NOT NULL
                        AND (NOT {omitPinnedJob} OR m."InboxScope" <> {RootTimedJobScope})
                        AND m."InboxScope" IN (0, /*park-input-scopes*/, {RootTimedJobScope})) ELSE 0 END AS "TotalRows"
            ), kept AS MATERIALIZED (
                SELECT m."Id", m."InboxScope", m."Seq", m."KeptBy",
                    (octet_length(m."Id") + octet_length(m."Kind") + coalesce(octet_length(m."Start"), 0)
                        + coalesce(octet_length(m."Payload"), 0) + coalesce(octet_length(m."ReplyTo"), 0)) AS "Bytes"
                FROM "elsa_engine_message" m WHERE m."Target" = {actor} AND m."Partition" = {partition} AND m."EventMatch" IS NULL
                    AND m."Done" AND m."KeptBy" IS NOT NULL
                    AND (NOT {omitPinnedJob} OR m."InboxScope" <> {RootTimedJobScope})
                    AND m."InboxScope" IN (0, /*park-input-scopes*/, {RootTimedJobScope})
                ORDER BY m."Seq", m."Id", m."InboxScope" LIMIT {InMemoryStore.ParkPageLimit + 1}
            ), quote AS (
                SELECT kept.*, row_number() OVER step AS "Ordinal", sum("Bytes") OVER step AS "QuoteBytes"
                FROM kept WINDOW step AS (ORDER BY "Seq", "Id", "InboxScope" ROWS UNBOUNDED PRECEDING)
            )
            SELECT q."Id", q."InboxScope", q."Seq", q."KeptBy", q."Bytes", total."TotalRows",
                m."Kind", m."Start" AS "Header", m."Payload", m."Due", m."ReplyTo", m."KeepUntil", m."JobGeneration", m."Sender"
            FROM quote q CROSS JOIN total LEFT JOIN "elsa_engine_message" m ON m."Id" = q."Id" AND m."InboxScope" = q."InboxScope" AND
                (q."Ordinal" = 1 OR (q."Ordinal" <= {InMemoryStore.ParkPageLimit} AND q."QuoteBytes" <= {ParkRecoveryCredit.LimitBytes}))
            ORDER BY q."Ordinal" /* bounded-park-page */
            """));
        await foreach (var row in envelopes.AsAsyncEnumerable().WithCancellation(token))
        {
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DurableKeyJson.Write(row))));
            kept.Add(new(row.Id, row.InboxScope, new(row.Id, row.InboxScope, row.KeptBy, digest, digest, row.Bytes)));
        }
        return kept;
    }

    private static async Task<List<SqliteKeptRow>?> BindSqliteParkPageAsync(KernelDb db, WorkerRoot root, long expected, bool suspended,
        FoundationParkMark mark, string? clearing, long cleared, string digest, int count, bool ends, Message command, CancellationToken token,
        string? children = null, string? jobs = null, bool omitPinnedJob = false)
    {
        var parentTerminate = IsRootChildTerminate(command);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "elsa_engine_actor" i JOIN "elsa_engine_root" b
                    ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                    AND b."Tenant" = i."Tenant" AND b."Reference" = i."Reference"
                WHERE b."Tenant" = {root.Tenant} AND b."Reference" = {root.Reference} AND b."Creation" = 1
                    AND i."Id" = {root.Actor} AND i."Partition" = {root.Partition} AND i."Revision" = {expected}
                    AND i."Status" = {(int)InstanceStatus.Faulted} AND NOT i."Retired" AND i."Suspended" = {suspended}
                    AND i."ParkAt" = {mark.At} AND i."ParkRevision" = {mark.Revision}
                    AND i."ParkClearing" IS NOT DISTINCT FROM {clearing} AND coalesce(i."ParkCleared", 0) = {cleared}
                    AND ({clearing} IS NULL OR i."ParkClearingKind" = {command.Kind})
                    AND i."TerminalAt" IS NULL AND i."TerminalRevision" IS NULL AND i."Fault" IS NOT NULL
                    AND i."Jobs" IS {jobs} AND i."Children" IS {children} AND i."CustomHandles" IS NULL
                    AND (NOT {parentTerminate} OR i."Parent" = {command.Sender})
                    AND NOT EXISTS (SELECT 1 FROM "elsa_engine_subscription" WHERE "Actor" = i."Id" AND "Partition" = i."Partition")) AS "Value"
            """).SingleAsync(token)) return null;

        var kept = await ReadSqliteKeptAsync(db, root.Actor, root.Partition, clearing is null, token, omitPinnedJob);
        var facts = kept.Select(row => row.Facts).ToArray();
        var persisted = parentTerminate ? command with { Operator = null } : command;
        if (KeptSetDigest(facts) != digest || PageLength(facts) != count || ends != (count == facts.Length) ||
            !await SettleSqliteRootInputsAsync(db, root.Reference, new(root.Actor, 1), [command.InboxKey], [persisted],
                suspended: clearing is not null, token, parked: true))
            return null;
        return kept.GetRange(0, count);
    }

    private static async Task<bool> ClearSqliteParkPageAsync(KernelDb db, WorkerRoot root, List<SqliteKeptRow> page, long window, CancellationToken token) =>
        await ClearSqliteParkRowsAsync(db, root, page, checked(await ReadSqliteParkClockAsync(db, token) + window), token);

    private static async Task<bool> ClearSqliteParkRowsAsync(KernelDb db, WorkerRoot root, IReadOnlyList<SqliteKeptRow> rows, long until, CancellationToken token)
    {
        foreach (var group in rows.GroupBy(row => row.Scope))
        {
            var ids = Json.Write(group.Select(row => row.Id).ToArray());
            // A creator has no outside delivery receipt. Its immutable birth and start receipt remain, and the consumed
            // creator itself leaves the mailbox as it would have done on a successful first turn. Private inputs also
            // have no receipt, and ordinary settlement removes them.
            if (group.Key is 0 or RootSelfScope)
            {
                if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM "elsa_engine_message" WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition}
                        AND "InboxScope" = {group.Key} AND "Done" AND "KeptBy" IS NOT NULL AND "EventMatch" IS NULL
                        AND "Id" IN (SELECT value FROM json_each({ids}))
                    """, token) != group.Count()) return false;
            }
            else if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "elsa_engine_message" SET "KeptBy" = NULL, "Payload" = NULL, "Start" = NULL, "ReplyTo" = NULL, "KeepUntil" = {until}
                WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "InboxScope" = {group.Key}
                    AND "Done" AND "KeptBy" IS NOT NULL AND "EventMatch" IS NULL
                    AND "Id" IN (SELECT value FROM json_each({ids}))
                """, token) != group.Count()) return false;
        }
        return true;
    }

    internal static async Task<bool> BindSqliteParkedTerminateAsync(KernelDb db, RootParkedTerminate turn, CancellationToken token)
    {
        var root = turn.Root;
        var actor = new CreationAddress(root.Actor, 1);
        var prior = turn.Jobs is null ? null : await ReadSqliteParkMarkAsync(db, root.Actor, root.Partition, token, endsAttachedChild: true);
        var omitPinnedJob = prior?.ParkJobResult is not null;
        var job = turn.Ends && turn.Jobs is not null
            ? await ReadRecoverableRootJobAsync(db, root.Actor, root.Partition, turn.Jobs, prior?.ParkJobResult, prior?.ParkLiveJob, token)
            : new RecoverableRootJob();
        if (job is null) return false;
        var pinned = job.Value.ConsumedId is not null ? 1 : 0;
        var page = await BindSqliteParkPageAsync(db, root, turn.Expected, turn.Suspended, turn.Mark, turn.Clearing, turn.Cleared,
            turn.KeptDigest, turn.Count - pinned, turn.Ends, turn.Command, token, turn.Children, turn.Jobs, omitPinnedJob);
        var window = turn.Command.Operator!.RootParkWindow!.Value;
        if (page is null || !await ClearSqliteParkPageAsync(db, root, page, window, token) ||
            turn.Ends && !await AbandonParkPublicationsAsync(db, root, token)) return false;
        if (turn.Ends && (!await ClearConsumedRootJobAsync(db, root.Actor, root.Partition, job.Value.ConsumedId, token) ||
            !await ClearTerminalRootSelfAsync(db, actor, root.Partition, turn.Expected, turn.SelfIssuer,
                includeImmediate: false, token))) return false;
        var total = checked(turn.Cleared + page.Count + pinned);
        var revision = turn.JournalRevision;
        var discard = turn.Ends && turn.Command.Kind == Kinds.Delete;
        var status = turn.Ends && !discard ? InstanceStatus.Cancelled : InstanceStatus.Faulted;
        var changed = turn.Ends ? await db.Database.ExecuteSqlInterpolatedAsync(UseSqliteRootClock(ClearParkJobPins(db, $"""
            UPDATE "elsa_engine_actor" SET "Revision" = {revision}, "WriteRevision" = {revision},
                "Children" = NULL, "Jobs" = NULL,
                "Status" = {(int)status}, "Suspended" = {discard && turn.Suspended}, "ParkAt" = NULL,
                "ParkRevision" = NULL, "ParkClearing" = NULL, "ParkClearingKind" = NULL, "ParkCleared" = NULL,
                "TerminalRevision" = {revision}, "TerminalAt" = /*sqlite-root-clock*/ /*park-job-result*/
            WHERE "Id" = {root.Actor} AND "Partition" = {root.Partition} AND "Revision" = {turn.Expected}
            """, turn.Jobs is not null)), token) : await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_actor" SET "Revision" = {revision}, "WriteRevision" = {revision},
                "ParkClearing" = {turn.Command.Id}, "ParkClearingKind" = {turn.Command.Kind}, "ParkCleared" = {total}
            WHERE "Id" = {root.Actor} AND "Partition" = {root.Partition} AND "Revision" = {turn.Expected}
            """, token);
        if (changed != 1) return false;
        await WriteRootListAsync(db, root.Actor, null, token);
        if (turn.Ends)
        {
            if (!turn.BindParkJobPage(job, out var effects)) return false;
            return (effects?.JobPage is not null || job.Value.Live is not { } live ||
                    await DeleteRootTimedRowsAsync(db, actor, live.Ids, token)) &&
                (effects is null || await effects.BindAsync(db, root.Tenant, token));
        }
        if (turn.Clearing is null)
            await db.Database.ExecuteSqlInterpolatedAsync(WithParkInputScopeParameters($"""
                UPDATE "elsa_engine_message" SET "Seen" = 0, "Trial" = 0
                WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "InboxScope" IN (/*park-input-scopes*/)
                    AND "EventMatch" IS NULL AND NOT "Done" AND NOT ("Id" >= 'operator/' AND "Id" < 'operator0')
                """), token);
        return await EnqueueSqliteParkControlAsync(db, root, turn.Command, turn.Mark, window, delay: 0, token);
    }

    // A refusal settles the exact operator envelope and leaves the Park and all kept inputs intact.
    internal static async Task<bool> BindSqliteParkedRefusalAsync(KernelDb db, RootParkedRefusal refusal, CancellationToken token)
    {
        var root = refusal.Root;
        var command = refusal.Command;
        var mark = command.Operator?.RootParkMark;
        if (!await refusal.MatchesProtectionRefusalsAsync(db, token)) return false;
        var suspended = (await ReadSqliteParkMarkAsync(db, root.Actor, root.Partition, token))?.Clearing is not null;
        if (!await SettleSqliteRootInputsAsync(db, root.Reference, new(root.Actor, 1), [command.InboxKey],
                [command], suspended, token, parked: true)) return false;
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_actor" SET "Revision" = {refusal.JournalRevision}, "WriteRevision" = {refusal.JournalRevision},
                "ParkClearing" = CASE WHEN {refusal.Stops} THEN NULL ELSE "ParkClearing" END,
                "ParkClearingKind" = CASE WHEN {refusal.Stops} THEN NULL ELSE "ParkClearingKind" END,
                "ParkCleared" = CASE WHEN {refusal.Stops} THEN NULL ELSE "ParkCleared" END
            WHERE "Id" = {root.Actor} AND "Partition" = {root.Partition} AND "Revision" = {refusal.Expected}
                AND "Status" = {(int)InstanceStatus.Faulted} AND NOT "Retired" AND "Suspended" = {refusal.Suspended}
                AND "ParkAt" > 0 AND "ParkRevision" > 0 AND "Fault" IS NOT NULL
                AND "TerminalAt" IS NULL AND "TerminalRevision" IS NULL
                AND "Tenant" = {root.Tenant} AND "Reference" = {root.Reference}
                AND (NOT {refusal.Retries} OR "ParkClearing" = {command.Id} AND "ParkClearingKind" = {command.Kind}
                    AND "ParkAt" = {mark?.At} AND "ParkRevision" = {mark?.Revision})
            """, token) != 1) return false;
        await WriteRootListAsync(db, root.Actor, null, token);
        return refusal.ProtectionRefusals is not { } previous || refusal.Stops ||
            await EnqueueSqliteParkControlAsync(db, root, command, mark!, command.Operator!.RootParkWindow!.Value,
                ParkRetryDelay(previous), token);
    }

    private static async Task<bool> EnqueueSqliteParkControlAsync(KernelDb db, WorkerRoot root, Message command,
        FoundationParkMark mark, long window, long delay, CancellationToken token)
    {
        var (id, header) = OperatorEnvelope.ClearControl(root.Reference, command.Id, command.Kind, mark, window, command.Operator!.RootThenDelete);
        var at = await ReadSqliteParkClockAsync(db, token);
        var due = delay == 0 ? 0 : checked(at + delay);
        var until = checked(at + window);
        await SqliteRootAdmission.EnqueueAsync(db, root.Actor, root.Partition, id, InboxKey.FoundationOccurrenceScope,
            command.Kind, header, null, due, until, replyTo: null, token);
        return true;
    }

    private static Task<long> ReadSqliteParkClockAsync(KernelDb db, CancellationToken token) => db.Database.SqlQueryRaw<long>(
        "SELECT " + SqliteCommitDialect.MillisecondClock + """ AS "Value" """).SingleAsync(token);
}
