using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresParkCheckpointStatements
{
    internal override string SelfContentBytes => """+ coalesce(octet_length(k."FoundationSelfContent"), 0)""";

    internal override string PrivateInbox => PostgresPrivateInboxView;

    internal override Task<ParkMarkRow?> ReadParkMarkAsync(KernelDb db, string actor, int partition, bool endsAttachedChild,
        CancellationToken token)
    {
        var clearing = RereadsParkFacts(db) ? """ "FoundationParkClearing" AS "Clearing", "FoundationParkCleared" AS "Cleared" """
            : """ NULL::text AS "Clearing", NULL::bigint AS "Cleared" """;
        var jobPin = RecordsConsumedRootJob(db) ? """ "FoundationParkJobResult" """ : "NULL::text";
        var livePin = RecordsConsumedRootJob(db) ? """ "FoundationParkLiveJob" """ : "NULL::text";
        return db.Database.SqlQueryRaw<ParkMarkRow>($"""
            SELECT "FoundationParkAt" AS "At", "FoundationParkRevision" AS "Revision",
                ("Jobs" IS NOT NULL OR "Children" IS NOT NULL) AND NOT ({"{2}"} AND "Parent" IS NOT NULL
                    AND ("Jobs" IS NULL OR {jobPin} IS NOT NULL OR {livePin} IS NOT NULL))
                    OR "CustomHandles" IS NOT NULL
                    OR EXISTS (SELECT 1 FROM "Subscriptions" s WHERE s."Instance" = "Instances"."Id") AS "Outstanding",
                EXISTS (SELECT 1 FROM "Messages" m WHERE m."Target" = "Instances"."Id" AND m."Partition" = "Instances"."Partition"
                    AND {PendingResidue}) AS "Residue",
                {clearing}, "Jobs", {jobPin} AS "ParkJobResult", {livePin} AS "ParkLiveJob" FROM "Instances"
            WHERE "Id" = {"{0}"} AND "Partition" = {"{1}"} AND NOT "Retired"
            """, actor, partition, endsAttachedChild).SingleOrDefaultAsync(token);
    }

    internal override async Task<(bool Fits, List<KeptRow> Kept)> ReadKeptFactsAsync(KernelDb db, string actor, int partition,
        bool recover, bool clear, bool omitsPinnedJob, CancellationToken token)
    {
        if (recover)
            return await ReadRecoveryRowsAsync(db, actor, partition, false, token);
        // While the clearing is open, its next control reads one page and its overflow row.
        var limit = clear ? InMemoryStore.ParkPageLimit + 1 : int.MaxValue;
        return (true, await ReadKeptAsync(db, actor, partition, false, token, limit));
    }

    internal override Task<List<KeptRow>> ReadKeptAsync(KernelDb db, string actor, int partition, bool lockRows, CancellationToken token,
        int limit = int.MaxValue) =>
        db.Database.SqlQueryRaw<KeptRow>($"""
            SELECT k."Id", k."InboxScope" AS "Scope", k."FoundationKeptBy" AS "KeptBy", {KeptDigest(db)} AS "Digest",
                {KeptEnvelopeDigest(db)} AS "Envelope", {KeptBytes(db)} AS "Bytes"
            FROM "Messages" k WHERE k."Target" = {"{0}"} AND k."Partition" = {"{1}"}
                AND {PostgresKeptParkInput(db, "k")} AND k."EventMatch" IS NULL AND k."Done" AND k."FoundationKeptBy" IS NOT NULL
            ORDER BY k."Seq", k."Id" COLLATE "C" {(limit < int.MaxValue ? $"LIMIT {limit}" : "")} {(lockRows ? "FOR UPDATE" : "")}
            """, actor, partition).ToListAsync(token);

    /// <summary>
    /// Binds a Recover or its refusal: locks the root at its expected revision, checks the Park facts the command was decided on,
    /// settles the command, then on recovery restores the arrivals as the next cohort, clears the consumed rows and clears the
    /// Park mark.
    /// </summary>
    internal override async Task<bool> BindRecoverAsync(KernelDb db, RootParkRecover turn, CancellationToken token)
    {
        var facts = turn.Command.Operator!.RootParkFacts!;
        FormattableString query = $"""
            SELECT i."FoundationParkAt" AS "At", i."FoundationParkRevision" AS "Revision", i."FoundationParkGeneration" AS "Generation",
                i."Fault", sha256(convert_to(i."State", 'UTF8')) AS "StateDigest",
                sha256(convert_to(i."FoundationHeader", 'UTF8')) AS "HeaderDigest", i."StateVersion", i."NextJobGeneration",
                /*park-job-result*/ AS "ParkJobResult", /*park-live-job*/ AS "ParkLiveJob"
            FROM "Instances" i JOIN "FoundationRootBirths" b
                ON b."Actor" = i."Id" AND b."Partition" = i."Partition" AND b."Creation" = 1
                AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference"
            WHERE i."Id" = {turn.Root.Actor} AND i."Partition" = {turn.Root.Partition} AND NOT i."Retired"
                AND (NOT {turn.Recovered} OR NOT i."Suspended") AND i."Status" = {(int)turn.Prior} AND i."Revision" = {turn.Expected}
                AND (NOT {turn.Recovered} OR i."Jobs" IS NOT DISTINCT FROM {facts.RecoverableJobRegistry}::text /*clearing*/)
                AND i."FoundationTenant" = {turn.Root.Tenant} AND i."FoundationReference" = {turn.Root.Reference}
            FOR UPDATE OF i
            """;
        var locked = await db.Database.SqlQuery<LockedRecover>(SelectParkJobPins(db, FormattableStringFactory.Create(
            query.Format.Replace("/*clearing*/", db.UsesRootComposedParkRecovery ? """AND i."FoundationParkClearing" IS NULL""" : "",
                StringComparison.Ordinal), query.GetArguments()))).ToListAsync(token);
        if (locked is not [var prior] || (prior.At is null) != (turn.Prior == InstanceStatus.Running)) return false;
        List<KeptRow> kept = [];
        if (turn.Recovered)
        {
            var read = await ReadRecoveryRowsAsync(db, turn.Root.Actor, turn.Root.Partition, true, token);
            kept = read.Kept;
            if (!read.Fits || facts.Mark != new FoundationParkMark(prior.Revision ?? 0, prior.At ?? 0) ||
                KeptSetDigest(kept) != facts.KeptDigest ||
                facts.KeepsQueuedCreator != KeepsQueuedRootCreator(db, turn.Root.Actor, kept)) return false;
            if ((facts.KeepsInlineRetry, facts.InlineRetry) !=
                await ReadInlineRetryAsync(db, turn.Root.Actor, turn.Root.Partition, kept, turn.SelfIssuer, token)) return false;
            if (await ReadRootParkTimersAsync(db, turn.Root.Actor, turn.Root.Partition, turn.SelfIssuer, lockRows: true, token) != facts.RestorableTimers)
                return false;
        }
        var footprint = turn.Recovered
            ? await ReadRecoverableRootJobAsync(db, turn.Root.Actor, turn.Root.Partition, facts.RecoverableJobRegistry, prior.ParkJobResult,
                prior.ParkLiveJob, token)
            : new RecoverableRootJob();
        if (footprint is not { } job || turn.Recovered && (job.KeepsRegistration != facts.KeepsRegisteredJob ||
            kept.Count(row => row.KeptBy == (short)ParkKeepReason.Consumed) + (job.ConsumedId is null ? 0 : 1) != facts.Consumed)) return false;
        var failed = turn.Recovered && facts.Mark is { } mark
            ? await ReadFailedParkDeliveryAsync(db, turn.Root.Tenant, turn.Root.Reference, mark, token) : null;
        if (turn.Recovered && failed != facts.FailedInput) return false;
        var retry = facts.RestoresFailedDelivery(turn.Command.Operator!);
        if (turn.Recovered && retry && (failed is null || !FitsRetryPage(kept, failed))) return false;
        if (turn.Recovered && !retry && failed is not null)
            await RememberSkippedParkEventAsync(db, turn.Root.Reference, failed, token);
        if (!await BindRootTimerRearmsAsync(db, turn.Root, turn.JournalRevision, turn.SelfIssuer, turn.Rearms, facts.RestorableTimers, token))
            return false;
        var envelope = turn.Command with { Operator = turn.Command.Operator with { RootParkFacts = null } };
        if (!await SettleRootInputsAsync(db, turn.Root.Reference, new(turn.Root.Actor, 1), [turn.Command.InboxKey], [envelope], turn.SelfIssuer,
            turn.WithheldInputs || db.UsesRootComposedParkRecovery && facts.Clearing is not null, token,
            parked: turn.Prior == InstanceStatus.Faulted))
            return false;

        if (!await BindRecoverableRootJobAsync(db, turn.Root.Actor, turn.Root.Partition, job, token)) return false;

        var generation = turn.Recovered ? checked(prior.Generation + 1) : prior.Generation;
        var update = ClearParkJobPins(db, $"""
            UPDATE "Instances" SET "Revision" = {turn.JournalRevision}, "FoundationWriteRevision" = {turn.JournalRevision},
                "Status" = CASE WHEN {turn.Recovered} THEN {(int)InstanceStatus.Running} ELSE "Status" END,
                "Fault" = CASE WHEN {turn.Recovered} THEN NULL ELSE "Fault" END,
                "Jobs" = CASE WHEN {turn.Recovered && !facts.KeepsRegisteredJob} THEN NULL ELSE "Jobs" END,
                "FoundationParkAt" = CASE WHEN {turn.Recovered} THEN NULL ELSE "FoundationParkAt" END,
                "FoundationParkRevision" = CASE WHEN {turn.Recovered} THEN NULL ELSE "FoundationParkRevision" END,
                "FoundationParkGeneration" = {generation} /*park-job-result*/
            WHERE "Id" = {turn.Root.Actor} AND "Partition" = {turn.Root.Partition} AND "Revision" = {turn.Expected}
            """, turn.Recovered);
        if (await db.Database.ExecuteSqlInterpolatedAsync(update, token) != 1) return false;
        await WriteRootListAsync(db, turn.Root.Actor, null, token);

        var arrived = kept.Where(row => row.KeptBy == (short)ParkKeepReason.Arrived).ToArray();
        var cleared = kept.Where(row => row.KeptBy == (short)ParkKeepReason.Consumed).ToArray();
        if (arrived.Length + cleared.Length != kept.Count) return false;
        var window = turn.Command.Operator.RootParkWindow!.Value;
        if (turn.Recovered && !await RestoreAsync()) return false;
        if (turn.Recovered && retry)
        {
            var now = await db.Database.SqlQueryRaw<long>(
                """SELECT floor(extract(epoch from transaction_timestamp()) * 1000)::bigint AS "Value" """).SingleAsync(token);
            if (!await ReleaseFailedParkDeliveryAsync(db, failed!, generation, checked(now + window), token)) return false;
            cleared = cleared.Where(row => (row.Id, row.Scope) != (failed!.Id, failed.Scope)).ToArray();
        }
        if (turn.Recovered && (!await ClearParkRowsAsync(db, turn.Root, cleared, window, token) ||
            !await RequeueParkPublicationsAsync(db, turn.Root, token))) return false;
        // The worker forgets inputs it read before Recover so the released cohort gets the first poll.
        // Pending calls and controls must become visible again even when they were read before the Park.
        if (turn.Recovered && db.UsesRootComposedParkRecovery)
            await db.Database.ExecuteSqlInterpolatedAsync(WithParkInputScopeParameters(db, $"""
                UPDATE "Messages" SET "Seen" = 0
                WHERE "Target" = {turn.Root.Actor} AND "Partition" = {turn.Root.Partition} AND "InboxScope" IN (/*park-input-scopes*/)
                    AND "EventMatch" IS NULL AND NOT "Done" AND "Seen" <> 0
                """), token);
        if (turn.Recovered && !await VerifyClearedParkRowsAsync(db, turn.Root, cleared, window, token)) return false;
        long? at = turn.Recovered ? null : prior.At, revision = turn.Recovered ? null : prior.Revision;
        var fault = turn.Recovered ? null : prior.Fault;
        var status = turn.Recovered ? InstanceStatus.Running : turn.Prior;
        var registry = facts.KeepsRegisteredJob ? facts.RecoverableJobRegistry : null;
        return await db.Database.SqlQuery<bool>(WithParkInputScopeParameters(db, $"""
            SELECT EXISTS (SELECT 1 FROM "Instances" WHERE "Id" = {turn.Root.Actor} AND "Partition" = {turn.Root.Partition}
                    AND "Revision" = {turn.JournalRevision} AND "FoundationWriteRevision" = {turn.JournalRevision} AND "Status" = {(int)status}
                    AND "Fault" IS NOT DISTINCT FROM {fault}::text AND "FoundationParkAt" IS NOT DISTINCT FROM {at}::bigint
                    AND "FoundationParkRevision" IS NOT DISTINCT FROM {revision}::bigint AND "FoundationParkGeneration" = {generation}
                    AND (NOT {turn.Recovered} OR "Jobs" IS NOT DISTINCT FROM {registry}::text)
                    AND "NextJobGeneration" IS NOT DISTINCT FROM {prior.NextJobGeneration}::bigint
                    AND "StateVersion" = {prior.StateVersion} AND sha256(convert_to("State", 'UTF8')) = {prior.StateDigest}
                    AND sha256(convert_to("FoundationHeader", 'UTF8')) = {prior.HeaderDigest})
                AND NOT ({turn.Recovered} AND EXISTS (SELECT 1 FROM "Messages" WHERE "Target" = {turn.Root.Actor}
                    AND "Partition" = {turn.Root.Partition} AND "InboxScope" IN (/*park-input-scopes*/) AND "FoundationKeptBy" IS NOT NULL))
                AND EXISTS (SELECT 1 FROM "FoundationActorList" WHERE "Tenant" = {turn.Root.Tenant} AND "Reference" = {turn.Root.Reference}
                    AND "Status" = {(int)status} AND "ParkAt" IS NOT DISTINCT FROM {at}::bigint
                    AND "ParkFault" IS NOT DISTINCT FROM {fault}::text AND "ParkRevision" IS NOT DISTINCT FROM {revision}::bigint)
            AS "Value"
            """)).SingleAsync(token);

        async Task<bool> RestoreAsync()
        {
            foreach (var scope in arrived.GroupBy(row => row.Scope))
            {
                var ids = scope.Select(row => row.Id).ToArray();
                var isSelf = scope.Key == RootSelfScope;
                if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "Messages" SET "Done" = false, "FoundationKeptBy" = NULL, "Seen" = 0, "Trial" = 0, "Attempts" = 0,
                        "FoundationReleasedBy" = {generation}, "KeepUntil" = CASE WHEN {isSelf} THEN NULL
                            ELSE floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {window} END
                    WHERE "Id" = ANY({ids}) AND "Target" = {turn.Root.Actor} AND "Partition" = {turn.Root.Partition}
                        AND "InboxScope" = {scope.Key} AND "EventMatch" IS NULL AND "Done" AND "FoundationKeptBy" = {(short)ParkKeepReason.Arrived}
                    """, token) != ids.Length) return false;

                var digests = await db.Database.SqlQueryRaw<string>($"""
                    SELECT {KeptDigestOf(db, "NULL::bigint", $"{(short)ParkKeepReason.Arrived}::smallint")} AS "Value"
                    FROM "Messages" k WHERE k."Id" = ANY({"{0}"}) AND k."Target" = {"{1}"} AND k."Partition" = {"{2}"}
                        AND k."InboxScope" = {"{3}"} AND k."EventMatch" IS NULL AND NOT k."Done" AND k."FoundationKeptBy" IS NULL
                        AND k."FoundationReleasedBy" = {"{4}"} AND k."Seen" = 0 AND k."Trial" = 0 AND k."Attempts" = 0
                        AND k."KeepUntil" IS NOT DISTINCT FROM CASE WHEN {"{5}"} THEN NULL
                            ELSE floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {"{6}"} END
                    ORDER BY k."Seq", k."Id" COLLATE "C"
                    """, ids, turn.Root.Actor, turn.Root.Partition, scope.Key, generation, isSelf, window).ToListAsync(token);
                if (!digests.SequenceEqual(scope.Select(row => row.Envelope))) return false;
            }
            return true;
        }
    }

    private sealed record PostgresRecoveryRow(bool Fits, string? Id, long? Scope, short? KeptBy, string? Digest, string? Envelope, long? Bytes);

    // Quote at most one page plus its overflow row before opening any arrival body. Consumed inputs are cleared
    // rather than released, so only their metadata is included in the recovery proof.
    private static async Task<(bool Fits, List<KeptRow> Kept)> ReadRecoveryRowsAsync(
        KernelDb db, string actor, int partition, bool lockRows, CancellationToken token)
    {
        var filter = $"""
            k."Target" COLLATE "C" = {"{0}"} AND k."Partition" = {"{1}"}
            AND k."EventMatch" IS NULL AND k."Done"
            """;
        var ordinary = ParkInputPredicate(db, """k."InboxScope" """.TrimEnd());
        var arrived = $"""k."FoundationKeptBy" = {(short)ParkKeepReason.Arrived}""";
        var rows = await db.Database.SqlQueryRaw<PostgresRecoveryRow>($"""
            WITH arrivals AS MATERIALIZED (
                SELECT {KeptBytes(db)} AS "Bytes"
                FROM "Messages" k WHERE {filter} AND {ordinary} AND {arrived}
                ORDER BY k."Seq", k."Id" COLLATE "C" LIMIT {InMemoryStore.ParkPageLimit + 1}
            ), quote AS MATERIALIZED (
                SELECT count(*) <= {InMemoryStore.ParkPageLimit}
                    AND (count(*) <= 1 OR sum("Bytes") <= {ParkRecoveryCredit.LimitBytes}) AS "Fits"
                FROM arrivals
            ), kept AS MATERIALIZED (
                SELECT k."Id", k."InboxScope" AS "Scope", k."Seq", k."FoundationKeptBy" AS "KeptBy",
                    CASE WHEN {arrived} THEN {KeptDigest(db)}
                        ELSE encode(sha256(convert_to(ROW(k."Seq", k."Kind", k."Due", k."KeepUntil")::text, 'UTF8')), 'hex') END AS "Digest",
                    CASE WHEN {arrived} THEN {KeptEnvelopeDigest(db)} ELSE '' END AS "Envelope",
                    CASE WHEN {arrived} THEN {KeptBytes(db)} ELSE 0 END AS "Bytes"
                FROM "Messages" k WHERE (SELECT "Fits" FROM quote) AND {filter} AND {PostgresKeptParkInput(db, "k")}
                    AND k."FoundationKeptBy" IN ({(short)ParkKeepReason.Consumed}, {(short)ParkKeepReason.Arrived})
                {(lockRows ? "FOR UPDATE OF k" : "")}
            )
            SELECT quote."Fits", kept."Id", kept."Scope", kept."KeptBy", kept."Digest", kept."Envelope", kept."Bytes"
            FROM quote LEFT JOIN kept ON true
            ORDER BY kept."Seq", kept."Id" COLLATE "C"
            """, actor, partition).ToListAsync(token);
        return (rows[0].Fits, rows.Where(row => row.Id is not null).Select(row =>
            new KeptRow(row.Id!, row.Scope!.Value, row.KeptBy!.Value, row.Digest!, row.Envelope!, row.Bytes!.Value)).ToList());
    }

    private static async Task<bool> ClearParkRowsAsync(KernelDb db, WorkerRoot root, IReadOnlyList<KeptRow> rows,
        long window, CancellationToken token)
    {
        foreach (var scope in rows.GroupBy(row => row.Scope))
        {
            var ids = scope.Select(row => row.Id).ToArray();
            FormattableString update = scope.Key is 0 or RootSelfScope ? (FormattableString)$"""
                DELETE FROM "Messages" WHERE "Id" = ANY({ids}) AND "Target" = {root.Actor} AND "Partition" = {root.Partition}
                    AND "InboxScope" = {scope.Key} AND "EventMatch" IS NULL AND "Done" AND "FoundationKeptBy" IS NOT NULL
                """ : $"""
                UPDATE "Messages" SET "FoundationKeptBy" = NULL, "Payload" = NULL, "Start" = NULL, "ReplyTo" = NULL,
                    "KeepUntil" = floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {window}
                WHERE "Id" = ANY({ids}) AND "Target" = {root.Actor} AND "Partition" = {root.Partition}
                    AND "InboxScope" = {scope.Key} AND "EventMatch" IS NULL AND "Done" AND "FoundationKeptBy" IS NOT NULL
                """;
            if (await db.Database.ExecuteSqlInterpolatedAsync(update, token) != ids.Length)
                return false;
        }
        return true;
    }

    private static async Task<bool> VerifyClearedParkRowsAsync(KernelDb db, WorkerRoot root, IReadOnlyList<KeptRow> rows,
        long window, CancellationToken token)
    {
        foreach (var scope in rows.GroupBy(row => row.Scope))
        {
            var ids = scope.Select(row => row.Id).ToArray();
            var expected = scope.Key is 0 or RootSelfScope ? 0 : ids.Length;
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT count(*) FILTER (WHERE "FoundationKeptBy" IS NULL AND "Done" AND "Payload" IS NULL AND "Start" IS NULL
                    AND "ReplyTo" IS NULL AND "KeepUntil" = floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {window}) = {expected}
                    AND count(*) = {expected} AS "Value"
                FROM "Messages" WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition} AND "InboxScope" = {scope.Key}
                    AND "EventMatch" IS NULL AND "Id" = ANY({ids})
                """).SingleAsync(token)) return false;
        }
        return true;
    }
}
