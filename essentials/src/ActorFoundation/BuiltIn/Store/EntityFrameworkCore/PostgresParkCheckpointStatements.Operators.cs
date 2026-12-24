using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresParkCheckpointStatements
{
    internal override string WithOutcomePrefixes(string query) => query;

    /// <summary>
    /// Binds a parked operator's refusal: locks the parked root, settles the command and moves the revision. A protected Delete's
    /// last page is retried after its backoff, or its clearing stops after the last allowed refusal.
    /// </summary>
    internal override async Task<bool> BindParkedRefusalAsync(KernelDb db, RootParkedRefusal refusal, CancellationToken token)
    {
        var locked = await db.Database.SqlQuery<LockedParkedRoot>($"""
            SELECT i."FoundationParkAt" AS "At", i."Fault", sha256(convert_to(i."State", 'UTF8')) AS "StateDigest",
                sha256(convert_to(i."FoundationHeader", 'UTF8')) AS "HeaderDigest", i."StateVersion",
                i."FoundationParkClearingKind" AS "ClearingKind"
            FROM "Instances" i JOIN "FoundationRootBirths" b
                ON b."Actor" = i."Id" AND b."Partition" = i."Partition" AND b."Creation" = 1
                AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference"
            WHERE i."Id" = {refusal.Root.Actor} AND i."Partition" = {refusal.Root.Partition} AND NOT i."Retired" AND i."Suspended" = {refusal.Suspended}
                AND i."Status" = {(int)InstanceStatus.Faulted} AND i."Revision" = {refusal.Expected} AND i."FoundationParkAt" IS NOT NULL
                AND i."Fault" IS NOT NULL AND i."FoundationTerminalRevision" IS NULL
                AND i."FoundationTenant" = {refusal.Root.Tenant} AND i."FoundationReference" = {refusal.Root.Reference}
                AND (NOT {refusal.Retries} OR i."FoundationParkClearing" = {refusal.Command.Id}
                    AND i."FoundationParkClearingKind" = {refusal.Command.Kind}
                    AND i."FoundationParkAt" = {refusal.Command.Operator?.RootParkMark?.At} AND i."FoundationParkRevision" = {refusal.Command.Operator?.RootParkMark?.Revision})
            FOR UPDATE OF i
            """).ToListAsync(token);
        if (locked is not [var prior] || !await refusal.MatchesProtectionRefusalsAsync(db, token)) return false;
        // Without Park arrivals, or while its Park is being cleared, the parked root withholds its ordinary inputs, so the
        // settled prefix is its operator rows. The envelope comparison binds a held command's exact reply address.
        if (!await SettleRootInputsAsync(db, refusal.Root.Reference, new(refusal.Root.Actor, 1), [refusal.Command.InboxKey], [refusal.Command], refusal.Issue,
                suspended: !db.UsesRootParkArrivals || prior.ClearingKind is not null, token, includePrivateInputs: false, parked: true)) return false;
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Instances" SET "Revision" = {refusal.JournalRevision}, "FoundationWriteRevision" = {refusal.JournalRevision},
                "FoundationParkClearing" = CASE WHEN {refusal.Stops} THEN NULL ELSE "FoundationParkClearing" END,
                "FoundationParkClearingKind" = CASE WHEN {refusal.Stops} THEN NULL ELSE "FoundationParkClearingKind" END,
                "FoundationParkCleared" = CASE WHEN {refusal.Stops} THEN NULL ELSE "FoundationParkCleared" END
            WHERE "Id" = {refusal.Root.Actor} AND "Partition" = {refusal.Root.Partition} AND "Revision" = {refusal.Expected}
            """, token) != 1) return false;
        await WriteRootListAsync(db, refusal.Root.Actor, null, token);
        if (refusal.ProtectionRefusals is { } refusals && !refusal.Stops)
        {
            // Retry the same last page after the backoff. The actor's kept rows never move on an unavailable result.
            var (id, header) = PostgresRootAdmission.ClearControl(refusal.Root.Reference, refusal.Command.Id, refusal.Command.Kind, refusal.Command.Operator!.RootParkMark!,
                refusal.Command.Operator.RootParkWindow!.Value, refusal.Command.Operator.RootThenDelete);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Messages" ("InboxScope", "Id", "Partition", "Target", "Kind", "Start", "Due", "KeepUntil", "Done", "Seen", "Attempts", "Trial")
                VALUES ({InboxKey.FoundationOccurrenceScope}, {id}, {refusal.Root.Partition}, {refusal.Root.Actor}, {refusal.Command.Kind}, {header},
                    floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {ParkRetryDelay(refusals)},
                    floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {refusal.Command.Operator.RootParkWindow.Value}, false, 0, 0, 0)
                """, token);
        }
        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "Instances" WHERE "Id" = {refusal.Root.Actor} AND "Partition" = {refusal.Root.Partition}
                    AND "Revision" = {refusal.JournalRevision} AND "FoundationWriteRevision" = {refusal.JournalRevision}
                    AND "Status" = {(int)InstanceStatus.Faulted} AND "Suspended" = {refusal.Suspended} AND "Fault" = {prior.Fault}
                    AND "FoundationParkAt" = {prior.At} AND "FoundationTerminalRevision" IS NULL AND "StateVersion" = {prior.StateVersion}
                    AND (NOT {refusal.Stops} OR "FoundationParkClearing" IS NULL AND "FoundationParkClearingKind" IS NULL AND "FoundationParkCleared" IS NULL)
                    AND sha256(convert_to("State", 'UTF8')) = {prior.StateDigest}
                    AND sha256(convert_to("FoundationHeader", 'UTF8')) = {prior.HeaderDigest})
                AND (NOT {db.UsesRootParkInspection} OR EXISTS (SELECT 1 FROM "FoundationActorList"
                    WHERE "Tenant" = {refusal.Root.Tenant} AND "Reference" = {refusal.Root.Reference} AND "Status" = {(int)InstanceStatus.Faulted}
                        AND "ParkAt" = {prior.At} AND "ParkFault" = {prior.Fault}
                        AND "ParkResolution" IS NOT DISTINCT FROM {ParkResolutionFor(refusal.Stops ? null : prior.ClearingKind)}::text))
            AS "Value"
            """).SingleAsync(token);
    }

    /// <summary>
    /// Binds a parked Terminate or Delete: locks the parked root at its Park mark, clears the next page of kept rows, and either
    /// ends the root or opens or advances its clearing with the next control.
    /// </summary>
    internal override async Task<bool> BindParkedTerminateAsync(KernelDb db, RootParkedTerminate terminate, CancellationToken token)
    {
        var parentTerminate = db.UsesRootChildren && IsRootChildTerminate(terminate.Command);
        var locked = await db.Database.SqlQuery<LockedParkedRoot>($"""
            SELECT i."FoundationParkAt" AS "At", i."Fault", sha256(convert_to(i."State", 'UTF8')) AS "StateDigest",
                sha256(convert_to(i."FoundationHeader", 'UTF8')) AS "HeaderDigest", i."StateVersion",
                i."FoundationParkClearingKind" AS "ClearingKind"
            FROM "Instances" i JOIN "FoundationRootBirths" b
                ON b."Actor" = i."Id" AND b."Partition" = i."Partition" AND b."Creation" = 1
                AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference"
            WHERE i."Id" = {terminate.Root.Actor} AND i."Partition" = {terminate.Root.Partition} AND NOT i."Retired" AND i."Suspended" = {terminate.Suspended}
                AND i."Status" = {(int)InstanceStatus.Faulted} AND i."Revision" = {terminate.Expected} AND i."FoundationParkAt" = {terminate.Mark.At}
                AND i."FoundationParkRevision" = {terminate.Mark.Revision} AND i."Fault" IS NOT NULL AND i."FoundationTerminalRevision" IS NULL
                AND i."Jobs" IS NOT DISTINCT FROM {terminate.Jobs}::text AND i."Children" IS NOT DISTINCT FROM {terminate.Children}::text
                AND i."CustomHandles" IS NULL
                AND (NOT {parentTerminate} OR i."Parent" = {terminate.Command.Sender})
                AND i."FoundationParkClearing" IS NOT DISTINCT FROM {terminate.Clearing}::text
                AND ({terminate.Clearing}::text IS NULL OR i."FoundationParkClearingKind" = {terminate.Command.Kind})
                AND coalesce(i."FoundationParkCleared", 0) = {terminate.Cleared}
                AND i."FoundationTenant" = {terminate.Root.Tenant} AND i."FoundationReference" = {terminate.Root.Reference}
            FOR UPDATE OF i
            """).ToListAsync(token);
        if (locked is not [var prior]) return false;
        RecoverableRootJob? job = null;
        if (terminate.Ends && terminate.Jobs is not null)
        {
            var pins = await db.Database.SqlQuery<ParkedJobPins>($"""
                SELECT "FoundationParkJobResult" AS "Result", "FoundationParkLiveJob" AS "Live"
                FROM "Instances" WHERE "Id" = {terminate.Root.Actor} AND "Partition" = {terminate.Root.Partition}
                """).SingleAsync(token);
            job = await ReadRecoverableRootJobAsync(db, terminate.Root.Actor, terminate.Root.Partition, terminate.Jobs, pins.Result, pins.Live, token);
            if (job is null) return false;
        }
        // Nothing is kept while a clearing is open, so a page reads and locks only its rows and one more; Open reads them all.
        var kept = await ReadKeptAsync(db, terminate.Root.Actor, terminate.Root.Partition, true, token, terminate.Clearing is null ? int.MaxValue : InMemoryStore.ParkPageLimit + 1);
        var page = kept.Take(PageLength(kept)).ToArray();
        // While a clearing is open the root receives only operator rows, so the settled prefix is its operator rows.
        // The digest refuses a row kept since the facts were read (M8): on one page the page count refuses it too, but on a
        // multi-page Open the page count stays the same, so the digest is the only check there.
        var persistedCommand = parentTerminate ? terminate.Command with { Operator = null } : terminate.Command;
        if (KeptSetDigest(kept) != terminate.KeptDigest || page.Length != terminate.Count || terminate.Ends != (page.Length == kept.Count) ||
            !await SettleRootInputsAsync(db, terminate.Root.Reference, new(terminate.Root.Actor, 1), [terminate.Command.InboxKey], [persistedCommand], terminate.SelfIssuer,
                suspended: !db.UsesRootParkArrivals || prior.ClearingKind is not null, token, includePrivateInputs: false, parked: true)) return false;
        var window = terminate.Command.Operator!.RootParkWindow!.Value;
        if (!await ClearParkRowsAsync(db, terminate.Root, page, window, token) ||
            terminate.Ends && !await AbandonParkPublicationsAsync(db, terminate.Root, token)) return false;
        var total = checked(terminate.Cleared + page.Length);
        // S5b-3b: a protected Delete's end keeps the row Faulted and its Suspended flag.
        var discards = terminate.Ends && terminate.Command.Kind == Kinds.Delete;
        var status = terminate.Ends && !discards ? InstanceStatus.Cancelled : InstanceStatus.Faulted;
        if (terminate.Ends && db.UsesRootChildren && !await ClearTerminalRootSelfAsync(db, new(terminate.Root.Actor, 1), terminate.Root.Partition,
            terminate.Expected, terminate.SelfIssuer, includeImmediate: false, token)) return false;
        FormattableString end = $"""
            UPDATE "Instances" SET "Revision" = {terminate.JournalRevision}, "FoundationWriteRevision" = {terminate.JournalRevision},
                "Status" = {(int)status}, "Suspended" = {discards} AND "Suspended", "Children" = NULL, "Jobs" = NULL,
                "FoundationParkAt" = NULL, "FoundationParkRevision" = NULL /*park-job-result*/,
                "FoundationParkClearing" = NULL, "FoundationParkClearingKind" = NULL, "FoundationParkCleared" = NULL,
                "FoundationTerminalRevision" = {terminate.JournalRevision},
                "FoundationTerminalAt" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint
            WHERE "Id" = {terminate.Root.Actor} AND "Partition" = {terminate.Root.Partition} AND "Revision" = {terminate.Expected}
                AND NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = {terminate.Root.Actor})
            """;
        FormattableString advance = $"""
            UPDATE "Instances" SET "Revision" = {terminate.JournalRevision}, "FoundationWriteRevision" = {terminate.JournalRevision},
                "FoundationParkClearing" = {terminate.Command.Id}, "FoundationParkClearingKind" = {terminate.Command.Kind}, "FoundationParkCleared" = {total}
            WHERE "Id" = {terminate.Root.Actor} AND "Partition" = {terminate.Root.Partition} AND "Revision" = {terminate.Expected}
            """;
        if (await db.Database.ExecuteSqlInterpolatedAsync(terminate.Ends ? ClearParkJobPins(db, end, job is not null) : advance, token) != 1)
            return false;
        await WriteRootListAsync(db, terminate.Root.Actor, null, token);
        if (!terminate.BindParkJobPage(job, out var effects)) return false;
        if (job is { } pinnedJob && (
            !await ClearConsumedRootJobAsync(db, terminate.Root.Actor, terminate.Root.Partition, pinnedJob.ConsumedId, token) ||
            pinnedJob.Live is { } live && effects?.JobPage is null &&
                !await DeleteRootTimedRowsAsync(db, new(terminate.Root.Actor, 1), live.Ids, token))) return false;
        // An Open withholds the root's inputs until the end: one the owner read ahead is marked unseen, and the owner forgets
        // its copy by the same predicate (Worker), so the next poll reads it again under the clearing's filter.
        if (terminate.Clearing is null && !terminate.Ends && ClearsParkInPages(db))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Messages" SET "Seen" = 0, "Trial" = 0
                WHERE "Target" = {terminate.Root.Actor} AND "Partition" = {terminate.Root.Partition}
                    AND "EventMatch" IS NULL AND NOT "Done"
                    AND ("InboxScope" IN ({RootSelfScope}, {RootJobScope}, {RootTimedJobScope})
                        OR "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "Id" NOT LIKE 'operator/%')
                """, token);
        if (!terminate.Ends)
        {
            // The next control, bound to the command's kind, operation and Park mark, clears the next page.
            var (id, header) = PostgresRootAdmission.ClearControl(terminate.Root.Reference, terminate.Command.Id, terminate.Command.Kind, terminate.Mark, window,
                terminate.Command.Operator.RootThenDelete);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Messages" ("InboxScope", "Id", "Partition", "Target", "Kind", "Start", "Due", "KeepUntil", "Done", "Seen", "Attempts", "Trial")
                VALUES ({InboxKey.FoundationOccurrenceScope}, {id}, {terminate.Root.Partition}, {terminate.Root.Actor}, {terminate.Command.Kind}, {header}, 0,
                    floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {window}, false, 0, 0, 0)
                """, token);
        }
        if (!await VerifyClearedParkRowsAsync(db, terminate.Root, page, window, token) ||
            effects is not null && !await effects.BindAsync(db, terminate.Root.Tenant, token)) return false;
        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "Instances" WHERE "Id" = {terminate.Root.Actor} AND "Partition" = {terminate.Root.Partition}
                    AND "Revision" = {terminate.JournalRevision} AND "FoundationWriteRevision" = {terminate.JournalRevision}
                    AND "Status" = {(int)status} AND "Suspended" = {(!terminate.Ends || discards) && terminate.Suspended}
                    AND "Fault" = {prior.Fault} AND "FoundationParkAt" IS NOT DISTINCT FROM {(terminate.Ends ? null : terminate.Mark.At)}::bigint
                    AND "FoundationParkRevision" IS NOT DISTINCT FROM {(terminate.Ends ? null : terminate.Mark.Revision)}::bigint
                    AND "FoundationParkClearing" IS NOT DISTINCT FROM {(terminate.Ends ? null : terminate.Command.Id)}::text
                    AND "FoundationParkClearingKind" IS NOT DISTINCT FROM {(terminate.Ends ? null : terminate.Command.Kind)}::text
                    AND "FoundationParkCleared" IS NOT DISTINCT FROM {(terminate.Ends ? null : total)}::bigint
                    AND "FoundationTerminalRevision" IS NOT DISTINCT FROM {(terminate.Ends ? terminate.JournalRevision : null)}::bigint
                    AND "StateVersion" = {prior.StateVersion} AND sha256(convert_to("State", 'UTF8')) = {prior.StateDigest}
                    AND sha256(convert_to("FoundationHeader", 'UTF8')) = {prior.HeaderDigest})
                AND (NOT {db.UsesRootParkInspection} OR EXISTS (SELECT 1 FROM "FoundationActorList"
                    WHERE "Tenant" = {terminate.Root.Tenant} AND "Reference" = {terminate.Root.Reference}
                        AND "Status" = {(int)status}
                        AND "ParkResolution" IS NOT DISTINCT FROM {ParkResolutionFor(terminate.Ends ? null : terminate.Command.Kind)}::text
                        AND ("ParkAt" IS NULL) = {terminate.Ends} AND ("EndedAt" IS NOT NULL) = {terminate.Ends}))
            AS "Value"
            """).SingleAsync(token);
    }
}
