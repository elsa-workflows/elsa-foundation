using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The root retirement statements for one engine (#6350 step 3): the retirement binder and the row lock of the live compound
/// root read. A member owns one operation's statements, parameters and result reading.
/// </summary>
internal abstract class RootRetirementStatements
{
    internal static RootRetirementStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootRetirementStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootRetirementStatements.Instance
        : throw new NotSupportedException("Root retirement has no statements for this database engine.");

    /// <summary>
    /// Binds the root's retirement in the turn's transaction: checks the exact checkpoint, settles the command, retires the
    /// Instances row and the root's rows, and writes the deletion marker. False rolls the turn back.
    /// </summary>
    internal abstract Task<bool> BindRetirementAsync(KernelDb db, EfStore.RootRetirement retirement, CancellationToken token);

    /// <summary>Ends the root's remaining inputs and deletes its history, outputs and recorded values.</summary>
    internal static Task<int> DeleteRootDataAsync(KernelDb db, WorkerRoot root, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_message" SET "Done" = true, "Payload" = NULL, "Start" = NULL, "ReplyTo" = NULL
            WHERE "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND "Target" = {root.Actor} AND "Partition" = {root.Partition} AND NOT "Done";
            DELETE FROM "elsa_engine_playback_scope" WHERE "Partition" = {root.Partition} AND "Actor" = {root.Actor};
            DELETE FROM "elsa_engine_playback_activity" WHERE "Partition" = {root.Partition} AND "Actor" = {root.Actor};
            DELETE FROM "elsa_engine_playback_gap" WHERE "Partition" = {root.Partition} AND "Actor" = {root.Actor};
            DELETE FROM "elsa_engine_journal" WHERE "Actor" = {root.Actor} AND "Partition" = {root.Partition} AND "Revision" > 0;
            DELETE FROM "elsa_engine_workflow_output" WHERE "Tenant" = {root.Tenant} AND "Reference" = {root.Reference};
            DELETE FROM "elsa_engine_recorded_value" WHERE "Tenant" = {root.Tenant} AND "Reference" = {root.Reference};
            DELETE FROM "elsa_engine_recorded_value_read" WHERE "Tenant" = {root.Tenant} AND "Reference" = {root.Reference};
            """, token);

    /// <summary>The clause that holds the live compound root's row until the transaction ends, on engines that lock rows.</summary>
    internal abstract string LiveRootLock { get; }
}

/// <summary>The PostgreSQL root retirement: row locks and the database clock.</summary>
internal sealed class PostgresRootRetirementStatements : RootRetirementStatements
{
    internal static readonly PostgresRootRetirementStatements Instance = new();

    private PostgresRootRetirementStatements() { }

    internal override async Task<bool> BindRetirementAsync(KernelDb db, EfStore.RootRetirement retirement, CancellationToken token)
    {
        var running = retirement.Current.Status == InstanceStatus.Running;
        var ending = running || retirement.Park is not null;
        var occurrence = InboxKey.FoundationOccurrenceScope;
        var clearsPrivate = retirement.Park is null;
        var rows = await db.Database.SqlQuery<long>($"""
            SELECT i."Revision" AS "Value" FROM "elsa_engine_actor" i
            JOIN "elsa_engine_root" b ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                AND b."Tenant" = i."Tenant" AND b."Reference" = i."Reference"
            WHERE b."Tenant" = {retirement.Root.Tenant} AND b."Reference" = {retirement.Root.Reference} AND b."Creation" = {retirement.Current.Actor.Creation}
                AND i."Id" = {retirement.Root.Actor} AND i."Partition" = {retirement.Root.Partition} AND i."Revision" = {retirement.Current.Revision}
                AND i."Status" = {(int)retirement.Current.Status} AND NOT i."Retired"
                AND i."Suspended" = {retirement.Current.Suspended}
                AND i."TerminalRevision" IS NOT DISTINCT FROM {retirement.Current.TerminalRevision}
                AND i."TerminalAt" IS NOT DISTINCT FROM {retirement.Current.TerminalAt}
                AND i."Jobs" IS NULL AND i."Children" IS NULL AND i."CustomHandles" IS NULL
                AND (i."Parent" IS NULL OR {!ending} AND i."TerminalRevision" = i."Revision")
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_subscription" s WHERE s."Actor" = i."Id")
                AND ({clearsPrivate} OR NOT EXISTS (SELECT 1 FROM "elsa_engine_message" m WHERE m."Target" = i."Id" AND m."Partition" = i."Partition"
                    AND NOT m."Done" AND (m."InboxScope" <> {occurrence} OR m."KeepUntil" IS NULL OR m."EventMatch" IS NOT NULL)))
            FOR UPDATE OF i
            """).ToListAsync(token);
        var thenDelete = retirement.Command.Operator?.RootThenDelete == true;
        if (rows.Count != 1 || retirement.Park is { } parked && (!await ClearParkedAsync(parked))) return false;
        // A parked root without Park arrivals, or one being cleared, receives only its operator rows.
        if (!await SettleRootInputsAsync(db, retirement.Root.Reference, retirement.Current.Actor, [retirement.Command.InboxKey], [retirement.Command], null,
                retirement.Park is null ? running && (retirement.Current.Suspended || retirement.WithheldInputs) : retirement.Park.Clearing is not null,
                token, parked: retirement.Park is not null))
            return false;

        if (retirement.RetentionEligible == false) return true;

        if (clearsPrivate && (!await ClearTerminalRootSelfAsync(db, retirement.Current.Actor, retirement.Root.Partition, retirement.Current.Revision, retirement.SelfIssuer, includeImmediate: true, token) ||
            await HasRootRetirementInboxResidueAsync(db, retirement.Root, token)))
            return false;

        var revision = checked(retirement.Current.Revision + 1);
        var status = running || retirement.Park is not null && thenDelete ? InstanceStatus.Cancelled : retirement.Current.Status;
        var terminalRevision = ending ? revision : retirement.Current.TerminalRevision;
        FormattableString retire = $"""
            WITH terminal AS MATERIALIZED (
                SELECT CASE WHEN {ending} THEN floor(extract(epoch from clock_timestamp()) * 1000)::bigint
                    ELSE {retirement.Current.TerminalAt} END AS "At")
            UPDATE "elsa_engine_actor" i SET "State" = 'null', "Header" = NULL, "StateWire" = NULL,
                "Model" = '', "Definition" = '', "Fault" = NULL, "StateVersion" = 1, "History" = {(int)History.Minimal},
                "NextJobGeneration" = NULL, "Suspended" = false, "Retired" = true, "Parent" = NULL,
                "Revision" = {revision}, "WriteRevision" = {revision},
                "Status" = {(int)status}, /*park*/
                "TerminalRevision" = CASE WHEN {ending} THEN {revision} ELSE "TerminalRevision" END,
                "TerminalAt" = terminal."At"
            FROM terminal
            WHERE i."Id" = {retirement.Root.Actor} AND i."Partition" = {retirement.Root.Partition} AND i."Revision" = {retirement.Current.Revision}
            RETURNING terminal."At" AS "Value"
            """;
        var updated = await db.Database.SqlQuery<long>(FormattableStringFactory.Create(retire.Format.Replace("/*park*/", retirement.Park is null ? "" : """
            "ParkAt" = NULL, "ParkRevision" = NULL, "ParkClearing" = NULL,
            "ParkClearingKind" = NULL, "ParkCleared" = NULL,
            """, StringComparison.Ordinal), retire.GetArguments())).ToListAsync(token);
        if (updated is not [var terminalAt]) return false;
        // The retired root leaves the actor list (EfStore.RootListWriter.cs).
        await WriteRootListAsync(db, retirement.Root.Actor, null, token);

        // Admission holds a shared lock on this root. The retirement lock fixes the set of remaining callers.
        var waiting = await db.Messages.FromSqlInterpolated($"""
            SELECT * FROM "elsa_engine_message" WHERE "InboxScope" = {occurrence} AND "Target" = {retirement.Root.Actor}
                AND "Partition" = {retirement.Root.Partition} AND NOT "Done" AND "ReplyTo" IS NOT NULL
                AND "Id" >= 'operator/' AND "Id" < 'operator0' AND "Payload" IS NULL
            ORDER BY "Seq" FOR UPDATE
            """).AsNoTracking().ToListAsync(token);
        foreach (var row in waiting)
        {
            var message = PostgresRootAdmission.DecodeOperator(row, retirement.Root.Reference);
            if (message.ReplyTo is { } route)
                (db.RetiredReplies ??= []).Add(new(row.Id, new(route, retirement.Root.Tenant)));
        }

        // #5756: a held direct input still pending here is answered once, as an operator command is: the in-memory
        // reference refuses an input that reaches a retired row (RetiredCreation), which its caller reads as "missing".
        // Direct admission also share-locks the root, so this lock fixes these callers too.
        var held = await db.Messages.FromSqlInterpolated($"""
            SELECT * FROM "elsa_engine_message" WHERE "InboxScope" = {occurrence} AND "Target" = {retirement.Root.Actor}
                AND "Partition" = {retirement.Root.Partition} AND NOT "Done" AND "ReplyTo" IS NOT NULL
                AND NOT ("Id" >= 'operator/' AND "Id" < 'operator0')
            ORDER BY "Seq" FOR UPDATE
            """).AsNoTracking().ToListAsync(token);
        foreach (var row in held)
        {
            var message = PostgresRootAdmission.DecodeDirect(row, retirement.Root.Reference, replies: true, liveEventWaits: true, scheduleControls: true,
                authoredEvents: true, publicEvents: true, keyedStarts: true);
            if (message.ReplyTo is { } route)
                (db.RetiredReplies ??= []).Add(new(row.Id, new(route, retirement.Root.Tenant)));
        }

        await DeleteRootDataAsync(db, retirement.Root, token);
        await ClearSkippedParkEventsAsync(db, retirement.Root.Reference, token);
        var marked = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_journal" ("Actor", "Partition", "Position", "Revision", "Entries")
            SELECT {retirement.Root.Actor}, {retirement.Root.Partition}, {retirement.Position}, -1, '["delete"]'
            WHERE EXISTS (SELECT 1 FROM "elsa_engine_actor" WHERE "Id" = {retirement.Root.Actor} AND "Partition" = {retirement.Root.Partition}
                AND "Tenant" = {retirement.Root.Tenant} AND "Reference" = {retirement.Root.Reference}
                AND "Revision" = {revision} AND "WriteRevision" = {revision}
                AND "Retired" AND "Status" = {(int)status} AND "State" = 'null'
                AND "Header" IS NULL AND "StateWire" IS NULL
                AND "TerminalRevision" = {terminalRevision} AND "TerminalAt" = {terminalAt})
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_actor_list" WHERE "Tenant" = {retirement.Root.Tenant} AND "Reference" = {retirement.Root.Reference})
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_journal" WHERE "Actor" = {retirement.Root.Actor} AND "Partition" = {retirement.Root.Partition})
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_message" WHERE "Target" = {retirement.Root.Actor} AND "Partition" = {retirement.Root.Partition}
                    AND (NOT "Done" OR "Payload" IS NOT NULL OR "Start" IS NOT NULL OR "ReplyTo" IS NOT NULL))
            """, token);
        return marked == 1 &&
            (await RootScheduleLineage.MarkRetiredAsync(db, retirement.Root.Tenant, retirement.Root.Reference,
                retirement.Root.Actor, retirement.Root.Partition, retirement.Position, token));

        // The Park, its clearing and its kept set as decided; the last kept rows are cleared as format 22 clears them.
        async Task<bool> ClearParkedAsync(ParkedRetirement parked)
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "elsa_engine_actor" WHERE "Id" = {retirement.Root.Actor} AND "Partition" = {retirement.Root.Partition}
                    AND "Revision" = {retirement.Current.Revision} AND "Status" = {(int)InstanceStatus.Faulted} AND "Fault" IS NOT NULL
                    AND "ParkAt" = {parked.Mark.At} AND "ParkRevision" = {parked.Mark.Revision}
                    AND "ParkClearing" IS NOT DISTINCT FROM {parked.Clearing}::text
                    AND ({parked.Clearing}::text IS NULL OR "ParkClearingKind" = {retirement.Command.Kind})
                    AND coalesce("ParkCleared", 0) = {parked.Cleared}) AS "Value"
                """).SingleAsync(token)) return false;
            var kept = await ParkCheckpointStatements.For(db).ReadKeptAsync(db, retirement.Root.Actor, retirement.Root.Partition, true, token,
                parked.Clearing is null ? int.MaxValue : InMemoryStore.ParkPageLimit + 1);
            if (KeptSetDigest(kept) != parked.KeptDigest || kept.Count != parked.Count || PageLength(kept) != kept.Count) return false;
            var ids = kept.Select(row => row.Id).ToArray();
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "elsa_engine_message" SET "KeptBy" = NULL, "Payload" = NULL, "Start" = NULL, "ReplyTo" = NULL,
                    "KeepUntil" = floor(extract(epoch from transaction_timestamp()) * 1000)::bigint + {retirement.Command.Operator!.RootParkWindow!.Value}
                WHERE "Id" = ANY({ids}) AND "Target" = {retirement.Root.Actor} AND "Partition" = {retirement.Root.Partition}
                    AND "InboxScope" = -4 AND "EventMatch" IS NULL AND "Done" AND "KeptBy" IS NOT NULL
                """, token) == ids.Length && await AbandonParkPublicationsAsync(db, retirement.Root, token);
        }
    }

    internal override string LiveRootLock => " FOR UPDATE OF i";
}

/// <summary>The SQLite root retirement: the owned immediate transaction holds the root, so reads take no row lock.</summary>
internal sealed class SqliteRootRetirementStatements : RootRetirementStatements
{
    internal static readonly SqliteRootRetirementStatements Instance = new();

    private SqliteRootRetirementStatements() { }

    internal override Task<bool> BindRetirementAsync(KernelDb db, EfStore.RootRetirement retirement, CancellationToken token) =>
        BindSqliteRootRetirementAsync(db, retirement, token);

    internal override string LiveRootLock => "";
}
