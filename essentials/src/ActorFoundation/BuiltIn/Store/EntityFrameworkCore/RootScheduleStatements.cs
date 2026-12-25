using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>What the store reads and writes about managed schedules, and which actor type owns them.</summary>
internal static class RootScheduleStatements
{
    internal sealed record OwnerMode(string? ScheduleActor);

    /// <summary>Binds an unbound owner mode to <paramref name="expected"/>. A bound mode is left as it is.</summary>
    internal static Task BindOwnerModeAsync(KernelDb db, string expected, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_schedule_owner_mode" SET "ScheduleActor" = {expected} WHERE "Singleton" = 1 AND "ScheduleActor" IS NULL
            """, token);

    /// <summary>The store's owner mode row, if any.</summary>
    internal static Task<OwnerMode?> ReadOwnerModeAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQuery<OwnerMode>($"""
            SELECT "ScheduleActor" FROM "elsa_engine_schedule_owner_mode" WHERE "Singleton" = 1
            """).SingleOrDefaultAsync(token);

    /// <summary>The tenant's schedule root for the key with its birth, if any.</summary>
    internal static Task<StoredScheduleRoot?> FindRootAsync(KernelDb db, string tenant, string key, CancellationToken token) =>
        db.Database.SqlQuery<StoredScheduleRoot>($"""
            SELECT schedule."Key", schedule."Definition", schedule."Reference", schedule."ActorType", birth."Tenant" AS "BirthTenant",
                birth."Actor" AS "BirthActor", birth."Partition" AS "BirthPartition", birth."Creation" AS "BirthCreation",
                birth."Creator" AS "BirthCreator"
            FROM "elsa_engine_schedule" schedule
            LEFT JOIN "elsa_engine_root" birth ON birth."Reference" = schedule."Reference"
            WHERE schedule."Tenant" = {tenant} AND schedule."Key" = {key}
            """).SingleOrDefaultAsync(token);

    /// <summary>The last control applied to the tenant's key, if any.</summary>
    internal static Task<ScheduleControlMark?> ReadControlAsync(KernelDb db, string tenant, string key, CancellationToken token) =>
        db.Database.SqlQuery<ScheduleControlMark>($"""
            SELECT "Tenant", "Key", "Definition", "ActorType", "Revision", "Kind", "Fingerprint", "Reference"
            FROM "elsa_engine_schedule_control" WHERE "Tenant" = {tenant} AND "Key" = {key}
            """).SingleOrDefaultAsync(token);

    /// <summary>Writes the first control of the key. Returns 0 when one exists.</summary>
    internal static Task<int> InsertControlAsync(KernelDb db, ScheduleControlMark next, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_schedule_control" ("Tenant", "Key", "Definition", "ActorType", "Revision", "Kind", "Fingerprint", "Reference")
            VALUES ({next.Tenant}, {next.Key}, {next.Definition}, {next.ActorType}, {next.Revision}, {next.Kind}, {next.Fingerprint}, {next.Reference})
            ON CONFLICT ("Tenant", "Key") DO NOTHING
            """, token);

    /// <summary>Replaces <paramref name="prior"/> with the later <paramref name="next"/>. Returns 0 when the stored control is no longer <paramref name="prior"/>.</summary>
    internal static Task<int> AdvanceControlAsync(KernelDb db, ScheduleControlMark next, ScheduleControlMark prior, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_schedule_control" SET "Revision" = {next.Revision}, "Kind" = {next.Kind},
                "Fingerprint" = {next.Fingerprint}, "Reference" = {next.Reference}
            WHERE "Tenant" = {next.Tenant} AND "Key" = {next.Key} AND "Definition" = {next.Definition} AND "ActorType" = {next.ActorType}
                AND "Revision" = {prior.Revision} AND "Revision" < {next.Revision} AND "Kind" = {prior.Kind}
                AND "Fingerprint" = {prior.Fingerprint} AND coalesce("Reference", '') = {prior.Reference ?? ""}
            """, token);

    /// <summary>
    /// The birth an accepted occurrence names, if any, with whether its lineage receipt exists and, with
    /// <paramref name="confirmRetirement"/>, whether the birth and its descendants are retired.
    /// </summary>
    internal static Task<StoredWorkflowBirth?> ReadOccurrenceBirthAsync(KernelDb db, string reference, bool confirmRetirement,
        CancellationToken token) =>
        db.Database.SqlQuery<StoredWorkflowBirth>($"""
            SELECT birth."Tenant", birth."Actor", birth."Partition", birth."Creation", birth."Creator", birth."Fingerprint",
                EXISTS (SELECT 1 FROM "elsa_engine_schedule_lineage" lineage WHERE lineage."Reference" = birth."Reference"
                    AND lineage."Tenant" = birth."Tenant" AND lineage."RootReference" = birth."Reference") AS "HasLineage",
                {confirmRetirement}
                AND EXISTS (
                    SELECT 1 FROM "elsa_engine_actor" instance
                    WHERE instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition"
                        AND instance."Tenant" = birth."Tenant" AND instance."Reference" = birth."Reference"
                        AND instance."Retired")
                AND EXISTS (SELECT 1 FROM "elsa_engine_schedule_lineage" member
                    WHERE member."Tenant" = birth."Tenant" AND member."Reference" = birth."Reference"
                        AND member."RootReference" = birth."Reference" AND member."Retired")
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_schedule_lineage" member
                    WHERE member."Tenant" = birth."Tenant" AND member."RootReference" = birth."Reference" AND NOT member."Retired")
                    AS "Retired"
            FROM "elsa_engine_root" birth
            WHERE birth."Reference" = {reference}
            """).SingleOrDefaultAsync(token);
}
