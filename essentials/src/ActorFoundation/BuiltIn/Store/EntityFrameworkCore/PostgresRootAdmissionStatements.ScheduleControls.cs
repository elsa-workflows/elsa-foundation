using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal override Task LockScheduleControlAsync(KernelDb db, string lockIdentity, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""SELECT pg_advisory_xact_lock(hashtextextended({lockIdentity}, 0))""", token);

    internal override Task<int> EnqueueScheduleControlAsync(KernelDb db, string tenant, ScheduleControlIntent intent, string actorType,
        string reference, (string Id, string Header, string? Payload, string Kind) envelope,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Messages" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start",
                "Done", "Seen", "Attempts", "Trial", "JobGeneration", "KeepUntil")
            SELECT {envelope.Id}, {InboxKey.FoundationOccurrenceScope}, b."Actor", b."Partition", {envelope.Kind}, 0,
                {envelope.Payload}, {envelope.Header}, false, 0, 0, 0, 0,
                floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {RootScheduleControls.InboxRetentionMilliseconds}
            FROM "FoundationScheduleRoots" s
            JOIN "FoundationRootBirths" b ON b."Reference" = s."Reference" AND b."Tenant" = s."Tenant"
            WHERE s."Tenant" = {tenant} AND s."Key" = {intent.Key.Key} AND s."Definition" = {intent.Key.Definition}
                AND s."ActorType" = {actorType} AND s."Reference" = {reference} AND b."Creation" = 1
            """, token);

    internal override async Task<RootStartWrite> WriteScheduledBirthAsync(KernelDb db, string tenant, ScheduledWorkflowBirth birth,
        string header, string? payload, CancellationToken token)
    {
        var creator = birth.Creator;
        FormattableString write = $"""
            /* accepted schedule occurrence */
            WITH birth AS (
                INSERT INTO "FoundationRootBirths" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
                VALUES ({tenant}, {birth.Reference}, {creator.Target.Id}, {creator.Target.Partition}, 1, {creator.InboxKey.Id}, {birth.Fingerprint}) ON CONFLICT DO NOTHING
                RETURNING "Tenant", "Reference", "Actor", "Partition", "Creator"
            ), lineage AS (
                INSERT INTO "FoundationScheduleLineage" ("Tenant", "Reference", "RootReference", "Retired")
                SELECT "Tenant", "Reference", "Reference", false FROM birth RETURNING "Reference"
            ), creator AS (
                INSERT INTO "Messages" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start",
                    "Done", "Seen", "Attempts", "Trial", "JobGeneration")
                SELECT birth."Creator", 0, birth."Actor", birth."Partition", {creator.Kind}, 0, {payload}::text, {header},
                    false, 0, 0, 0, 0 FROM birth RETURNING "Id"
            )
            SELECT EXISTS (SELECT 1 FROM birth) AS "Claimed",
                EXISTS (SELECT 1 FROM creator) AND EXISTS (SELECT 1 FROM lineage) AS "Enqueued"
            """;
        return (await db.Database.SqlQuery<RootStartWrite>(write).ToListAsync(token)).Single();
    }
}
