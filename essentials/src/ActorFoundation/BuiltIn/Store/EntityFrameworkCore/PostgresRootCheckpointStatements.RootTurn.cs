using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootCheckpointStatements
{
    /// <summary>
    /// Binds a running root's turn checkpoint: locks the exact revision, checks the content budget and header, settles the
    /// turn's inputs, recalls, timed rows and terminal timers, then updates the Instances row, the root list, child effects and
    /// values. A turn that consumes only its own inputs settles and updates in one statement.
    /// </summary>
    internal override async Task<bool> BindRootTurnAsync(KernelDb db, EfStore.RootTurnCheckpoint turn, CancellationToken cancellationToken)
    {
        var family = EfStore.RootStatePrefix(db);
        var jobs = turn.JobState is null ? turn.Current.Jobs : turn.JobState.Jobs;
        var terminalHeader = db.UsesRootTermination && turn.Status == InstanceStatus.Running
            ? EfStore.RootTerminalHeaderBytes(turn.Current.Model, turn.Current.Definition) : 0;
        var reserve = Math.Max(0, terminalHeader - System.Text.Encoding.UTF8.GetByteCount(turn.Header));
        var projectedBytes = db.UsesRootStableBody ? EfStore.StableContentBytes(family, turn.State, turn.Header, turn.Wire, jobs, reserve, turn.Status == InstanceStatus.Running ? turn.Growth : 0)
            : await EfStore.MeasureRootContentAsync(db, family.Length + reserve, turn.State, turn.Header, jobs, cancellationToken,
                comparePriorSize: true);
        var overBudget = projectedBytes > EfStore.RootContentBytes;

        var home = new InstanceRef(turn.Current.Actor.Id).Partition;
        var locked = await db.Database.SqlQuery<EfStore.LockedRoot>($"""
            SELECT i."FoundationHeader" AS "Header", CASE WHEN {overBudget}
                THEN octet_length(i."State")::bigint + octet_length(i."FoundationHeader") + coalesce(octet_length(i."Jobs"), 0)
                ELSE 0 END AS "ContentBytes",
                CASE WHEN {overBudget} THEN octet_length(i."FoundationHeader") ELSE 0 END AS "HeaderBytes"
            FROM "Instances" i JOIN "FoundationRootBirths" b
                ON b."Reference" = i."FoundationReference" AND b."Tenant" = i."FoundationTenant"
                AND b."Actor" = i."Id" AND b."Partition" = i."Partition"
            WHERE b."Reference" = {turn.Reference} AND b."Tenant" = {turn.Tenant} AND b."Creation" = {turn.Current.Actor.Creation}
                AND i."Id" = {turn.Current.Actor.Id} AND i."Partition" = {home} AND i."Revision" = {turn.Current.Revision}
                AND i."Status" = {(int)InstanceStatus.Running} AND NOT i."Retired" AND i."Suspended" = {turn.Current.Suspended}
                AND i."FoundationTerminalAt" IS NULL AND i."FoundationTerminalRevision" IS NULL
                AND i."Jobs" IS NOT DISTINCT FROM {turn.Current.Jobs} AND i."NextJobGeneration" IS NOT DISTINCT FROM {turn.Current.NextJobGeneration}
            FOR UPDATE OF i
            """).ToListAsync(cancellationToken);
        if (locked is not [var prior]) return false;
        var old = DurableKeyJson.Read<EfStore.RootHeader>(prior.Header);
        if (old.Model != turn.Current.Model || old.Definition != turn.Current.Definition) return false;

        // Compare an old over-budget row under the exact locked revision. The
        // physical write and its projection may each stay put or shrink.
        var contentBytes = projectedBytes - reserve;
        var priorProjection = prior.ContentBytes + Math.Max(0, terminalHeader - prior.HeaderBytes);
        if (overBudget && (db.UsesRootStableBody || contentBytes > Math.Max(EfStore.RootContentBytes, prior.ContentBytes) ||
            projectedBytes > Math.Max(EfStore.RootContentBytes, priorProjection)))
            throw new StoreException(Failure.Definite, EfStore.RootContentFailure);

        if (turn.OperatorSuspension is not null && !db.UsesRootOperatorProtocol || turn.OperatorTermination && !db.UsesRootTermination)
            return false;
        var ended = turn.Status is InstanceStatus.Finished or InstanceStatus.Faulted or InstanceStatus.Cancelled;
        var nextJobGeneration = turn.JobState is null ? turn.Current.NextJobGeneration : turn.JobState.NextGeneration;
        if (turn.ConsumesOnlyOwnInputs && await BindOwnInputsAsync(db, turn, family, home, jobs, nextJobGeneration, ended, cancellationToken) is { } bound)
            return bound;
        if (turn.TimedJob)
        {
            if (!await EfStore.ConsumeRootTimedInputsAsync(db, turn.Current.Actor, turn.Inputs, turn.JobCompletion, cancellationToken)) return false;
        }
        else if (turn.Inputs is [var job] && job.Kind == Kinds.Job)
        {
            if (turn.Current.Suspended || turn.JobCompletion is not { } completed ||
                !await EfStore.ConsumeRootJobAsync(db, turn.Current.Actor, completed.Original, cancellationToken)) return false;
        }
        else if (!await EfStore.SettleRootInputsAsync(db, turn.Reference, turn.Current.Actor, turn.Inputs.Select(input => input.InboxKey).ToArray(), turn.Inputs, turn.Issue,
                     turn.Current.Suspended || turn.WithheldInputs, cancellationToken)) return false;
        if (turn.Recalls is { Length: > 0 })
        {
            // A recall is idempotent. Only an existing private row addressed by this creation changes.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM "Messages" WHERE "InboxScope" = {EfStore.RootSelfScope} AND "Id" = ANY({turn.Recalls})
                    AND "Target" = {turn.Current.Actor.Id} AND "Sender" = {turn.Current.Actor.Id} AND "Partition" = {home}
                    AND ("Kind" = {EfStore.RootSelfWire} OR {db.UsesRootPrivateParkInputs} AND "Kind" = {EfStore.RootSelfTimerWire})
                    AND "EventMatch" IS NULL AND "KeepUntil" IS NULL AND NOT "Done"
                """, cancellationToken);
        }
        if (turn.SettledJobs is { Length: > 0 } && !await EfStore.DeleteRootTimedRowsAsync(db, turn.Current.Actor, turn.SettledJobs, cancellationToken))
            return false;
        if (ended && !await EfStore.ClearTerminalRootSelfAsync(db, turn.Current.Actor, home, turn.Current.Revision, turn.Issue, includeImmediate: false, cancellationToken))
            return false;
        // This preview cannot create or discharge qualified waits. A terminal commit may fulfil
        // UnsubscribeAll here only when the exact root has no physical subscriptions.
        var encoded = family + turn.State;
        var updated = await db.Database.ExecuteSqlInterpolatedAsync(EfStore.AddRootWire(db, $"""
            UPDATE "Instances" SET "State" = {encoded}, "FoundationHeader" = {turn.Header}, "StateVersion" = {turn.StateVersion}, /*root-wire*/
                "Status" = {(int)turn.Status}, "Revision" = {turn.JournalRevision}, "FoundationWriteRevision" = {turn.JournalRevision},
                "Suspended" = {turn.OperatorSuspension ?? turn.Current.Suspended},
                "Jobs" = {jobs}, "NextJobGeneration" = {nextJobGeneration},
                "Children" = CASE WHEN {turn.ChildEffects is not null} THEN {turn.ChildEffects?.Children} ELSE "Children" END,
                "FoundationTerminalRevision" = CASE WHEN {ended} THEN {turn.JournalRevision} ELSE NULL END,
                "FoundationTerminalAt" = CASE WHEN {ended} THEN floor(extract(epoch from clock_timestamp()) * 1000)::bigint ELSE NULL END
            WHERE "Id" = {turn.Current.Actor.Id} AND "Partition" = {home} AND "FoundationTenant" = {turn.Tenant}
                AND "FoundationReference" = {turn.Reference} AND "Revision" = {turn.Current.Revision}
                AND (NOT {ended} OR NOT EXISTS (SELECT 1 FROM "Subscriptions"
                    WHERE "Instance" = {turn.Current.Actor.Id}))
            """, turn.Wire), cancellationToken);
        if (updated == 1) await EfStore.WriteRootListAsync(db, turn.Current.Actor.Id, turn.Header, cancellationToken);
        return updated == 1 && (turn.ChildEffects is null || await turn.ChildEffects.BindAsync(db, turn.Tenant, cancellationToken)) &&
            (turn.Values is not { Count: > 0 } values ||
            await EfStore.WriteRootValuesAsync(db, turn.Current.Actor, values, cancellationToken));
    }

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
    private static async Task<bool?> BindOwnInputsAsync(KernelDb db, EfStore.RootTurnCheckpoint turn, string family, int home, string? jobs, long? nextJobGeneration,
        bool ended, CancellationToken cancellationToken)
    {
        if (turn.Inputs.Any(input => input.InboxKey.Id.StartsWith(EfStore.ChildCascadePrefix(turn.Reference), StringComparison.Ordinal))) return null;
        var consumed = turn.Inputs.Select(input => input.InboxKey.Id).ToArray();
        var origin = CreationProtocol.Origin(turn.Current.Actor.Id, turn.Current.Actor.Creation);
        var cohort = db.UsesRootParkRecovery
            ? $"""AND EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = m."Target" AND i."Partition" = m."Partition" {EfStore.RootReleasedCohortFilter(db)})""" : "";
        // A root that ends clears its remaining timers page by page with an authenticity check in the process. When
        // it has none, which is the usual case, there is nothing to clear.
        var residual = ended && db.UsesRootPrivateParkInputs ? $"""
            SELECT 1 FROM "Messages" r WHERE r."Target" = /*actor*/ AND r."Partition" = /*home*/ AND {EfStore.UnkeptRootSelf}
                AND r."Sender" = /*actor*/ AND r."Start" IS NULL AND r."KeepUntil" IS NULL AND r."ReplyTo" IS NULL AND r."JobGeneration" = 0
                AND r."Kind" = '{EfStore.RootSelfTimerWire}' AND r."Payload" IS NOT NULL
                AND r."Id" COLLATE "C" > /*origin-from*/ AND r."Id" COLLATE "C" < /*origin-until*/ AND r."Id" <> ALL(/*consumed*/)
            LIMIT 1
            """ : "SELECT 1 WHERE false";
        FormattableString statement = $"""
            WITH settled AS MATERIALIZED (
                SELECT * FROM "FoundationRootMessages" m WHERE "Target" = {turn.Current.Actor.Id} AND "Partition" = {home}
                    AND ("InboxScope" = {InboxKey.FoundationOccurrenceScope} OR "InboxScope" = {EfStore.RootSelfScope}) AND "EventMatch" IS NULL
                    AND NOT "Done" AND "Due" <= /*clock*/ /*cohort*/
                ORDER BY "Seq" LIMIT {consumed.Length} FOR UPDATE OF m
            ), residual AS MATERIALIZED (/*residual*/), consumed AS (
                DELETE FROM "Messages" d USING settled s WHERE d."InboxScope" = {EfStore.RootSelfScope} AND d."Id" = ANY({consumed})
                    AND s."Id" = d."Id" AND s."InboxScope" = d."InboxScope"
                    AND d."Target" = {turn.Current.Actor.Id} AND d."Partition" = {home} AND NOT d."Done" AND d."EventMatch" IS NULL
                    AND d."KeepUntil" IS NULL AND NOT EXISTS (SELECT 1 FROM residual)
                    AND (NOT {ended} OR NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = {turn.Current.Actor.Id}))
                RETURNING d."Id"
            ), updated AS (
                UPDATE "Instances" SET "State" = {family + turn.State}, "FoundationHeader" = {turn.Header}, "StateVersion" = {turn.StateVersion}, /*root-wire*/
                    "Status" = {(int)turn.Status}, "Revision" = {turn.JournalRevision}, "FoundationWriteRevision" = {turn.JournalRevision},
                    "Suspended" = {turn.Current.Suspended}, "Jobs" = {jobs}, "NextJobGeneration" = {nextJobGeneration},
                    "Children" = CASE WHEN {turn.ChildEffects is not null} THEN {turn.ChildEffects?.Children} ELSE "Children" END,
                    "FoundationTerminalRevision" = CASE WHEN {ended} THEN {turn.JournalRevision} ELSE NULL END,
                    "FoundationTerminalAt" = CASE WHEN {ended} THEN /*clock*/ ELSE NULL END
                WHERE "Id" = {turn.Current.Actor.Id} AND "Partition" = {home} AND "FoundationTenant" = {turn.Tenant}
                    AND "FoundationReference" = {turn.Reference} AND "Revision" = {turn.Current.Revision}
                    AND (NOT {ended} OR NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = {turn.Current.Actor.Id}))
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
            .Replace("/*clock*/", EfStore.RootClockMilliseconds, StringComparison.Ordinal);
        if (format.Contains("/*actor*/", StringComparison.Ordinal))
            format = format.Replace("/*actor*/", Argument(turn.Current.Actor.Id), StringComparison.Ordinal)
                .Replace("/*home*/", Argument(home), StringComparison.Ordinal)
                .Replace("/*origin-from*/", Argument(origin + "#"), StringComparison.Ordinal)
                .Replace("/*origin-until*/", Argument(origin + "$"), StringComparison.Ordinal)
                .Replace("/*consumed*/", Argument(consumed), StringComparison.Ordinal);
        var rows = await db.Messages.FromSqlInterpolated(EfStore.AddRootWire(db,
            System.Runtime.CompilerServices.FormattableStringFactory.Create(format, [.. arguments]), turn.Wire))
            .AsNoTracking().ToListAsync(cancellationToken);
        if (rows.Count == 0) return null;
        await EfStore.WriteRootListAsync(db, turn.Current.Actor.Id, turn.Header, cancellationToken);
        return EfStore.MatchesSettledInputs(db, rows, turn.Reference, turn.Current.Actor, turn.Inputs.Select(input => input.InboxKey).ToArray(), turn.Inputs, turn.Issue) &&
            (turn.ChildEffects is null || await turn.ChildEffects.BindAsync(db, turn.Tenant, cancellationToken));
    }
}
