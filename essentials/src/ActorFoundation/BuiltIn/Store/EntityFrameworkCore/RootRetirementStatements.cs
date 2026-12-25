using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>Deletes what a deleted run leaves behind: its data at once, and its last rows when their time has passed.</summary>
internal abstract class RootRetirementStatements
{
    internal static RootRetirementStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootRetirementStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootRetirementStatements.Instance
        : throw new NotSupportedException("Root retirement has no statements for this database engine.");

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
            DELETE FROM "elsa_engine_exclusive_start" WHERE {references};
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
}

/// <summary>One statement on PostgreSQL. Several hosts can run it at once.</summary>
internal sealed class PostgresRootRetirementStatements : RootRetirementStatements
{
    internal static readonly PostgresRootRetirementStatements Instance = new();

    private PostgresRootRetirementStatements() { }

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

}

/// <summary>The SQLite root retirement: the owned immediate transaction holds the root, so reads take no row lock.</summary>
internal sealed class SqliteRootRetirementStatements : RootRetirementStatements
{
    internal static readonly SqliteRootRetirementStatements Instance = new();

    private SqliteRootRetirementStatements() { }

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

}
