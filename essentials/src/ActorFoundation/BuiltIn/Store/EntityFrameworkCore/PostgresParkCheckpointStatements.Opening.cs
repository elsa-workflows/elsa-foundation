using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresParkCheckpointStatements
{
    /// <summary>
    /// Binds a Park opening or keep: locks the root at its expected revision, writes the Park mark, keeps the dispatched inputs
    /// and verifies the stored row. A recorded timed result opens only a new Park on a profile that settles timed jobs.
    /// </summary>
    internal override async Task<bool> BindOpeningAsync(KernelDb db, RootParkOpening park, CancellationToken cancellationToken)
    {
        var recorded = park.Inputs is [{ FoundationJobResult: true }];
        if (recorded && (!park.Opening || !db.UsesRootTimedJobSettlement)) return false;
        var priorStatus = park.Opening ? InstanceStatus.Running : InstanceStatus.Faulted;
        FormattableString read = $"""
            SELECT floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "At", i."FoundationParkAt" AS "ParkAt",
                /*open-revision*/ AS "OpenRevision", sha256(convert_to(i."State", 'UTF8')) AS "StateDigest",
                sha256(convert_to(i."FoundationHeader", 'UTF8')) AS "HeaderDigest", i."StateVersion"
            FROM "Instances" i JOIN "FoundationRootBirths" b
                ON b."Actor" = i."Id" AND b."Partition" = i."Partition" AND b."Creation" = 1
                AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference"
                AND (NOT {park.RetriesInitialTurn} OR b."Fingerprint" = {park.Root.Fingerprint})
            WHERE i."Id" = {park.Root.Actor} AND i."Partition" = {park.Root.Partition} AND NOT i."Retired"
                AND i."Suspended" = {park.Suspended} AND i."Status" = {(int)priorStatus} AND i."Revision" = {park.Expected}
                AND (i."FoundationParkAt" IS NULL) = {park.Opening} /*no-clearing*/
                AND ({park.Opening} OR i."Fault" = {park.EncodedFault})
                AND i."Jobs" IS NOT DISTINCT FROM {park.Jobs} AND i."NextJobGeneration" IS NOT DISTINCT FROM {park.NextJobGeneration}
                AND i."FoundationTenant" = {park.Root.Tenant} AND i."FoundationReference" = {park.Root.Reference}
            FOR UPDATE OF i
            """;
        var openRevisionColumn = db.RecordsRootParkRevision ? """i."FoundationParkRevision" """ : "NULL::bigint";
        var locked = await db.Database.SqlQuery<LockedParkCheckpoint>(FormattableStringFactory.Create(
            read.Format.Replace("/*open-revision*/", openRevisionColumn, StringComparison.Ordinal)
                // S5b-2: nothing is kept while the Park is being cleared.
                .Replace("/*no-clearing*/", db.UsesRootParkedOperators ? """AND i."FoundationParkClearing" IS NULL""" : "", StringComparison.Ordinal),
            read.GetArguments()))
            .ToListAsync(cancellationToken);
        if (locked is not [var prior] || db.RecordsRootParkRevision &&
            (park.Opening ? prior.OpenRevision is not null : prior.OpenRevision is not > 0 || prior.OpenRevision > park.Expected)) return false;

        var parkAt = prior.ParkAt ?? prior.At;
        var openRevision = prior.OpenRevision ?? park.JournalRevision;
        FormattableString write = $"""
            UPDATE "Instances" SET "Status" = {(int)InstanceStatus.Faulted}, "Fault" = {park.EncodedFault},
                "Revision" = {park.JournalRevision}, "FoundationWriteRevision" = {park.JournalRevision}, "FoundationParkAt" = {parkAt}
                /*open-revision*/ /*park-job-result*/ /*park-live-job*/
            WHERE "Id" = {park.Root.Actor} AND "Partition" = {park.Root.Partition} AND "Revision" = {park.Expected}
            """;
        if (db.RecordsRootParkRevision)
            write = FormattableStringFactory.Create(
                write.Format.Replace("/*open-revision*/", $$""", "FoundationParkRevision" = {{{write.ArgumentCount}}}""", StringComparison.Ordinal),
                [.. write.GetArguments(), openRevision]);
        var keys = park.Inputs.Select(ParkStorageId).ToArray();
        var pinsResult = recorded && RecordsConsumedRootJob(db);
        var live = park.Opening && !recorded && park.Jobs is not null
            ? await ReadLiveRootJobAsync(db, park.Root.Actor, park.Root.Partition, park.Model, park.Jobs, cancellationToken) : null;
        if (live is not null) await ProtectLiveJobAsync(db, park.Root.Actor, park.Root.Partition, live, cancellationToken);
        write = WithLiveParkJob(db, WithParkJobResult(db, write, pinsResult ? keys[0] : null), live?.Proof);
        if (!pinsResult && await db.Database.ExecuteSqlInterpolatedAsync(write, cancellationToken) != 1) return false;

        // A different input can mature between dispatch and Park. Lock the dispatched identities.
        var keptInputs = new List<(long Scope, string[] Ids, MessageEntity[] Pending)>();
        foreach (var group in park.Inputs.GroupBy(ParkStorageScope).OrderBy(group => group.Key))
        {
            var ids = group.Select(ParkStorageId).ToArray();
            var pending = await KeepInputsAsync(db, park, group.Key, ids, group.ToArray(), prior.At, pinsResult, cancellationToken);
            if (pending is null) return false;
            keptInputs.Add((group.Key, ids, pending));
        }
        if (pinsResult && await db.Database.ExecuteSqlInterpolatedAsync(write, cancellationToken) != 1) return false;
        await WriteRootListAsync(db, park.Root.Actor, null, cancellationToken);
        if (park.Publication is { } publication && !await publication.KeepAsync(db, park.Root, cancellationToken)) return false;
        if (park.Returned.Length != 0 && await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Messages" SET "Seen" = 0
            WHERE "Id" = ANY({park.Returned}) AND "Id" LIKE 'operator/%' AND "Target" = {park.Root.Actor} AND "Partition" = {park.Root.Partition}
                AND "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "EventMatch" IS NULL AND NOT "Done"
            """, cancellationToken) != park.Returned.Length) return false;
        // S5b: a keep, of either reason, changes the kept set, so a pending command that carries Park facts (a Recover
        // or a Terminate that names a Park) is read again with fresh ones. The owner forgets the copy it read ahead of
        // this keep only where its facts say so, by the same predicate.
        if (RereadsParkFacts(db))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Messages" SET "Seen" = 0, "Trial" = 0
                WHERE "Target" = {park.Root.Actor} AND "Partition" = {park.Root.Partition} AND "InboxScope" = {InboxKey.FoundationOccurrenceScope}
                    AND "EventMatch" IS NULL AND NOT "Done" AND "Id" LIKE 'operator/%' AND "Start" LIKE {ParkSelectedOperator}
                """, cancellationToken);
        if (db.UsesRootChildren)
            await db.Database.ExecuteSqlRawAsync($"""
                UPDATE "Messages" m SET "Seen" = 0, "Trial" = 0
                WHERE m."Target" = {"{0}"} AND m."Partition" = {"{1}"} AND m."InboxScope" = {InboxKey.FoundationOccurrenceScope}
                    AND m."EventMatch" IS NULL AND NOT m."Done" AND {RootChildNoticePredicate("m")}
                """, [park.Root.Actor, park.Root.Partition], cancellationToken);
        if (park.Reason == ParkKeepReason.Consumed)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM "Subscriptions" WHERE "Instance" = {park.Root.Actor} AND "Partition" = {park.Root.Partition}
                """, cancellationToken);

        foreach (var (scope, ids, pending) in keptInputs)
        {
            var retained = await ReadInputsAsync(db, park, scope, ids, prior.At, kept: true, cancellationToken);
            if (!retained.Select(Envelope).SequenceEqual(pending.Select(Envelope))) return false;
        }

        var stored = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM "Instances" WHERE "Id" = {park.Root.Actor} AND "Partition" = {park.Root.Partition}
                    AND "FoundationTenant" = {park.Root.Tenant} AND "FoundationReference" = {park.Root.Reference}
                    AND "Revision" = {park.JournalRevision} AND "FoundationWriteRevision" = {park.JournalRevision}
                    AND "Status" = {(int)InstanceStatus.Faulted} AND "Fault" = {park.EncodedFault} AND "FoundationParkAt" = {parkAt}
                    AND "Suspended" = {park.Suspended} AND "StateVersion" = {prior.StateVersion} AND sha256(convert_to("State", 'UTF8')) = {prior.StateDigest}
                    AND sha256(convert_to("FoundationHeader", 'UTF8')) = {prior.HeaderDigest}
                    AND "Jobs" IS NOT DISTINCT FROM {park.Jobs} AND "NextJobGeneration" IS NOT DISTINCT FROM {park.NextJobGeneration}
            )
            AND NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = {park.Root.Actor} AND "Partition" = {park.Root.Partition})
            AS "Value"
            """).SingleAsync(cancellationToken);
        if (db.RecordsRootParkRevision && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "Instances" WHERE "Id" = {park.Root.Actor} AND "Partition" = {park.Root.Partition}
                AND "Revision" = {park.JournalRevision} AND "FoundationParkRevision" = {openRevision}) AS "Value"
            """).SingleAsync(cancellationToken)) return false;
        return stored && (park.ChildEffects is null || await park.ChildEffects.BindAsync(db, park.Root.Tenant, cancellationToken)) &&
            (!db.UsesRootParkInspection || await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "FoundationActorList"
                WHERE "Tenant" = {park.Root.Tenant} AND "Reference" = {park.Root.Reference}
                    AND "Status" = {(int)InstanceStatus.Faulted} AND "ParkAt" = {parkAt} AND "ParkFault" = {park.EncodedFault})
            AS "Value"
            """).SingleAsync(cancellationToken));
    }

    private static async Task<MessageEntity[]?> KeepInputsAsync(KernelDb db, RootParkOpening park, long scope, string[] ids,
        Message[] expected, long now, bool pinsResult, CancellationToken token)
    {
        var pending = await ReadInputsAsync(db, park, scope, ids, now, kept: false, token);
        var decoded = pending.Select(row => DecodeRootInput(db, row, park.Root.Reference, park.SelfIssuer, timed: scope == RootTimedJobScope));
        if (!ParkInputsMatch(decoded, expected)) return null;

        if (pinsResult) await ReleaseProtectedTimedJobsAsync(db, park.Root.Actor, ids, token);
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Messages" SET "Done" = true, "Trial" = 0, "FoundationKeptBy" = {(short)park.Reason}
            WHERE "Target" = {park.Root.Actor} AND "Partition" = {park.Root.Partition} AND "InboxScope" = {scope}
                AND "Id" = ANY({ids}) AND "EventMatch" IS NULL AND NOT "Done" AND "FoundationKeptBy" IS NULL
            """, token) == ids.Length ? pending : null;
    }

    private static Task<MessageEntity[]> ReadInputsAsync(KernelDb db, RootParkOpening park, long scope, string[] ids, long now,
        bool kept, CancellationToken token)
    {
        var source = scope == RootSelfScope ? PostgresPrivateInboxView : "\"Messages\"";
        var state = kept ? """AND m."Trial" = 0 AND m."FoundationKeptBy" = {6} ORDER BY m."Seq" """ :
            """AND m."FoundationKeptBy" IS NULL ORDER BY m."Seq" FOR UPDATE OF m""";
        var sql = $$"""
            SELECT * FROM {{source}} m WHERE m."Target" = {0} AND m."Partition" = {1} AND m."InboxScope" = {2}
                AND m."Id" = ANY({3}) AND m."EventMatch" IS NULL AND m."Due" <= {4} AND m."Done" = {5} {{state}}
            """;
        object[] args = [park.Root.Actor, park.Root.Partition, scope, ids, now, kept];
        if (kept) args = [.. args, (short)park.Reason];
        return db.Messages.FromSqlInterpolated(FormattableStringFactory.Create(sql, args)).AsNoTracking().ToArrayAsync(token);
    }

    private static object Envelope(MessageEntity row) => new
    {
        row.Id, row.Seq, row.Kind, row.Payload, row.Start, row.Sender, row.Due, row.KeepUntil, row.ReplyTo,
        row.JobGeneration, row.Seen, row.Attempts
    };
}
