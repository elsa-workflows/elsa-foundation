using System.Runtime.CompilerServices;
using System.Text.Json;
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

    /// <summary>Ends the remaining inputs of <paramref name="roots"/>, takes them off the actor list and deletes their history, outputs and recorded values.</summary>
    internal static Task<int> DeleteRootDataAsync(KernelDb db, IReadOnlyCollection<RetiredRoot> roots, CancellationToken token)
    {
        var rows = JournalStatements.For(db).JsonRows("r", [("vTenant", "text"), ("vReference", "text"), ("vActor", "text"), ("vPartition", "integer")]);
        var actors = $"""("Partition", "Actor") IN (SELECT "vPartition", "vActor" FROM {rows})""";
        var references = $"""("Tenant", "Reference") IN (SELECT "vTenant", "vReference" FROM {rows})""";
        return db.Database.ExecuteSqlRawAsync($"""
            UPDATE "elsa_engine_message" SET "Done" = true, "Payload" = NULL, "Start" = NULL, "ReplyTo" = NULL
            WHERE ("Partition", "Target") IN (SELECT "vPartition", "vActor" FROM {rows}) AND "InboxScope" = {InboxKey.FoundationOccurrenceScope} AND NOT "Done";
            DELETE FROM "elsa_engine_playback_scope" WHERE {actors};
            DELETE FROM "elsa_engine_playback_activity" WHERE {actors};
            DELETE FROM "elsa_engine_playback_gap" WHERE {actors};
            DELETE FROM "elsa_engine_journal" WHERE {actors} AND "Revision" > 0;
            DELETE FROM "elsa_engine_workflow_output" WHERE {references};
            DELETE FROM "elsa_engine_recorded_value" WHERE {references};
            DELETE FROM "elsa_engine_recorded_value_read" WHERE {references};
            DELETE FROM "elsa_engine_actor_list" WHERE {references};
            DELETE FROM "elsa_engine_park_skipped_event" WHERE "Reference" IN (SELECT "vReference" FROM {rows});
            UPDATE "elsa_engine_schedule_lineage" SET "Retired" = true WHERE "Reference" IN (SELECT "vReference" FROM {rows});
            """, [JsonSerializer.Serialize(roots.Select(root => new object[] { root.Tenant, root.Reference, root.Actor, root.Partition }))], token);
    }

    /// <summary>
    /// Deletes up to <paramref name="count"/> retired runs whose <c>KeepUntil</c> has passed, with their birth, stored response,
    /// schedule lineage and deletion marker. A run that something still needs is kept for another <see cref="NeededRunDelay"/>, so
    /// that such runs don't slow every sweep. Several nodes may run it at once.
    /// </summary>
    internal abstract string DeleteExpiredRuns(int count);

    private protected static readonly TimeSpan NeededRunDelay = TimeSpan.FromDays(1);

    private protected static string Expired(string clock, int count) => $"""
        FROM "elsa_engine_actor" i WHERE i."KeepUntil" < (SELECT {clock}) ORDER BY i."KeepUntil" LIMIT {count}
        """;

    /// <summary>
    /// Whether something still needs the last rows of a run <c>i</c>: it still has to delete its children, a child names it as its
    /// parent, a run that descends from it still holds its schedule occurrence, or it is a schedule itself.
    /// </summary>
    private protected const string Needed = """
        EXISTS (SELECT 1 FROM "elsa_engine_child_cascade" c WHERE c."Reference" = i."Reference")
            OR EXISTS (SELECT 1 FROM "elsa_engine_actor" child WHERE child."Parent" = i."Id")
            OR EXISTS (SELECT 1 FROM "elsa_engine_schedule_lineage" member
                WHERE member."Tenant" = i."Tenant" AND member."RootReference" = i."Reference" AND NOT member."Retired")
            OR EXISTS (SELECT 1 FROM "elsa_engine_schedule" schedule WHERE schedule."Reference" = i."Reference")
        """;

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
            UPDATE "elsa_engine_actor" i SET /*retired*/,
                "Status" = {(int)status}, /*park*/
                "TerminalRevision" = CASE WHEN {ending} THEN {revision} ELSE "TerminalRevision" END,
                "TerminalAt" = terminal."At"
            FROM terminal
            WHERE i."Id" = {retirement.Root.Actor} AND i."Partition" = {retirement.Root.Partition} AND i."Revision" = {retirement.Current.Revision}
            RETURNING terminal."At" AS "Value"
            """;
        var updated = await db.Database.SqlQuery<long>(FormattableStringFactory.Create(retire.Format.Replace("/*retired*/", RetiredColumns(db)).Replace("/*park*/", retirement.Park is null ? "" : """
            "ParkAt" = NULL, "ParkRevision" = NULL, "ParkClearing" = NULL,
            "ParkClearingKind" = NULL, "ParkCleared" = NULL,
            """, StringComparison.Ordinal), retire.GetArguments())).ToListAsync(token);
        if (updated is not [var terminalAt]) return false;

        // Admission holds a shared lock on this root. The retirement lock fixes the set of remaining callers.
        var waiting = await db.Messages.FromSqlInterpolated($"""
            SELECT * FROM "elsa_engine_message" WHERE "InboxScope" = {occurrence} AND "Target" = {retirement.Root.Actor}
                AND "Partition" = {retirement.Root.Partition} AND NOT "Done" AND "ReplyTo" IS NOT NULL
                AND "Id" >= 'operator/' AND "Id" < 'operator0' AND "Payload" IS NULL
            ORDER BY "Seq" FOR UPDATE
            """).AsNoTracking().ToListAsync(token);
        foreach (var row in waiting)
        {
            var message = OperatorRows.Decode(row, retirement.Root.Reference);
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

        await DeleteRootDataAsync(db, [new(retirement.Root.Tenant, retirement.Root.Reference, retirement.Root.Actor, retirement.Root.Partition)], token);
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
        return marked == 1;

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

    internal override string DeleteExpiredRuns(int count) => $"""
        WITH expired AS (
            SELECT i."Id", {Needed} AS "Needed" {Expired(EfStore.PostgresJournalClock, count)} FOR UPDATE SKIP LOCKED
        ), kept AS (
            UPDATE "elsa_engine_actor" SET "KeepUntil" = {EfStore.PostgresJournalClock} + {(long)NeededRunDelay.TotalMilliseconds}
            WHERE "Id" = ANY(ARRAY(SELECT "Id" FROM expired WHERE "Needed"))
        ), gone AS (
            DELETE FROM "elsa_engine_actor" WHERE "Id" = ANY(ARRAY(SELECT "Id" FROM expired WHERE NOT "Needed"))
            RETURNING "Id", "Partition", "Reference"
        ), marker AS (
            DELETE FROM "elsa_engine_journal" j USING gone WHERE j."Partition" = gone."Partition" AND j."Actor" = gone."Id"
        ), response AS (
            DELETE FROM "elsa_engine_root_response" r USING gone WHERE r."Reference" = gone."Reference"
        ), lineage AS (
            DELETE FROM "elsa_engine_schedule_lineage" l USING gone WHERE l."Reference" = gone."Reference"
        )
        DELETE FROM "elsa_engine_root" b USING gone WHERE b."Reference" = gone."Reference"
        """;

    internal override string LiveRootLock => " FOR UPDATE OF i";
}

/// <summary>The SQLite root retirement: the owned immediate transaction holds the root, so reads take no row lock.</summary>
internal sealed class SqliteRootRetirementStatements : RootRetirementStatements
{
    internal static readonly SqliteRootRetirementStatements Instance = new();

    private SqliteRootRetirementStatements() { }

    internal override Task<bool> BindRetirementAsync(KernelDb db, EfStore.RootRetirement retirement, CancellationToken token) =>
        BindSqliteRootRetirementAsync(db, retirement, token);

    // Each statement commits alone and reads the clock again, so an actor row goes only once its other rows are gone.
    internal override string DeleteExpiredRuns(int count)
    {
        const string clock = SqliteCommitDialect.MillisecondClock;
        var gone = $"""FROM (SELECT * {Expired(clock, count)}) i WHERE NOT ({Needed})""";
        return $"""
            UPDATE "elsa_engine_actor" SET "KeepUntil" = {clock} + {(long)NeededRunDelay.TotalMilliseconds}
                WHERE "Id" IN (SELECT i."Id" FROM (SELECT * {Expired(clock, count)}) i WHERE {Needed});
            DELETE FROM "elsa_engine_journal" WHERE ("Partition", "Actor") IN (SELECT i."Partition", i."Id" {gone});
            DELETE FROM "elsa_engine_root_response" WHERE "Reference" IN (SELECT i."Reference" {gone});
            DELETE FROM "elsa_engine_root" WHERE "Reference" IN (SELECT i."Reference" {gone});
            DELETE FROM "elsa_engine_schedule_lineage" WHERE "Reference" IN (SELECT i."Reference" {gone})
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_root" b WHERE b."Reference" = "elsa_engine_schedule_lineage"."Reference");
            DELETE FROM "elsa_engine_actor" AS a WHERE a."Id" IN (SELECT i."Id" {gone})
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_root" b WHERE b."Reference" = a."Reference")
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_root_response" r WHERE r."Reference" = a."Reference")
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_schedule_lineage" l WHERE l."Reference" = a."Reference")
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_journal" j WHERE j."Partition" = a."Partition" AND j."Actor" = a."Id")
            """;
    }

    internal override string LiveRootLock => "";
}
