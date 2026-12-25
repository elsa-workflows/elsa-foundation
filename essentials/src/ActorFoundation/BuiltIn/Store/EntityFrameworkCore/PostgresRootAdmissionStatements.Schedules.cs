using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    /// <summary>Claims the schedule key and writes its root's birth and first message in one statement.</summary>
    internal static async Task<RootStartWrite> InsertScheduleRootAsync(KernelDb db, string tenant, ScheduleRootKey key, string actorType,
        RootCreation root, CancellationToken token)
    {
        var creator = root.Creator;
        var (header, payload) = root.Encode();
        return (await db.Database.SqlQuery<RootStartWrite>($"""
            WITH claimed AS (
                INSERT INTO "elsa_engine_schedule" ("Tenant", "Key", "Definition", "Reference", "ActorType")
                VALUES ({tenant}, {key.Key}, {key.Definition}, {root.Reference}, {actorType})
                ON CONFLICT ("Tenant", "Key") DO NOTHING RETURNING "Reference"
            ), birth AS (
                INSERT INTO "elsa_engine_root" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
                SELECT {tenant}, "Reference", {creator.Target.Id}, {creator.Target.Partition}, 1, {creator.InboxKey.Id}, {root.Fingerprint}
                FROM claimed
                RETURNING "Actor", "Partition", "Creator"
            ), creator AS (
                INSERT INTO "elsa_engine_message" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start",
                    "Done", "Seen", "Attempts", "Trial", "JobGeneration")
                SELECT birth."Creator", 0, birth."Actor", birth."Partition", {creator.Kind}, 0, {payload}::text, {header},
                    false, 0, 0, 0, 0 FROM birth
                RETURNING "Id"
            )
            SELECT EXISTS (SELECT 1 FROM claimed) AS "Claimed",
                EXISTS (SELECT 1 FROM creator) AS "Enqueued"
            """).ToListAsync(token)).Single();
    }

    /// <summary>Writes a scheduled workflow's birth, lineage and first message in one statement.</summary>
    internal static async Task<RootStartWrite> InsertScheduledWorkflowAsync(KernelDb db, string tenant, RootCreation workflow, CancellationToken token)
    {
        var creator = workflow.Creator;
        var (header, payload) = workflow.Encode();
        return (await db.Database.SqlQuery<RootStartWrite>($"""
            /* accepted schedule occurrence */
            WITH birth AS (
                INSERT INTO "elsa_engine_root" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint", "Executable")
                VALUES ({tenant}, {workflow.Reference}, {creator.Target.Id}, {creator.Target.Partition}, 1, {creator.InboxKey.Id},
                    {workflow.Fingerprint}, {StartLabels.Executable(creator.Start)})
                ON CONFLICT DO NOTHING
                RETURNING "Tenant", "Reference", "Actor", "Partition", "Creator"
            ), lineage AS (
                INSERT INTO "elsa_engine_schedule_lineage" ("Tenant", "Reference", "RootReference", "Retired")
                SELECT "Tenant", "Reference", "Reference", false FROM birth RETURNING "Reference"
            ), creator AS (
                INSERT INTO "elsa_engine_message" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start",
                    "Done", "Seen", "Attempts", "Trial", "JobGeneration")
                SELECT birth."Creator", 0, birth."Actor", birth."Partition", {creator.Kind}, 0, {payload}::text, {header},
                    false, 0, 0, 0, 0 FROM birth RETURNING "Id"
            )
            SELECT EXISTS (SELECT 1 FROM birth) AS "Claimed",
                EXISTS (SELECT 1 FROM creator) AND EXISTS (SELECT 1 FROM lineage) AS "Enqueued"
            """).ToListAsync(token)).Single();
    }

    /// <summary>Puts a control message in the schedule root's inbox. Returns 0 when the root is not stored as given.</summary>
    internal static Task<int> InsertScheduleControlMessageAsync(KernelDb db, StoredScheduleRoot root, ScheduleControlMessage message,
        TimeSpan keepFor, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_message" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start",
                "Done", "Seen", "Attempts", "Trial", "JobGeneration", "KeepUntil")
            SELECT {message.Id}, {InboxKey.FoundationOccurrenceScope}, b."Actor", b."Partition", {message.Kind}, 0,
                {message.Payload}, {message.Header}, false, 0, 0, 0, 0,
                floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {(long)keepFor.TotalMilliseconds}
            FROM "elsa_engine_schedule" s
            JOIN "elsa_engine_root" b ON b."Reference" = s."Reference" AND b."Tenant" = s."Tenant"
            WHERE s."Tenant" = {root.BirthTenant} AND s."Key" = {root.Key} AND s."Definition" = {root.Definition}
                AND s."ActorType" = {root.ActorType} AND s."Reference" = {root.Reference} AND b."Creation" = 1
            """, token);

    /// <summary>Serializes schedule controls on <paramref name="lockIdentity"/> until the current transaction ends.</summary>
    internal static Task LockScheduleControlAsync(KernelDb db, string lockIdentity, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""SELECT pg_advisory_xact_lock(hashtextextended({lockIdentity}, 0))""", token);
}
