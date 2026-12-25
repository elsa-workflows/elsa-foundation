using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The schedule statements PostgreSQL and SQLite share. Each engine supplies the child insert.
/// </summary>
internal abstract class CommonRootScheduleStatements : RootScheduleStatements
{
    internal override Task<LineageMember?> ReadLineageMemberAsync(KernelDb db, string reference, CancellationToken token) =>
        db.Database.SqlQuery<LineageMember>($"""
            SELECT "Tenant", "RootReference", "Retired" FROM "elsa_engine_schedule_lineage" WHERE "Reference" = {reference}
            """).SingleOrDefaultAsync(token);

    internal override Task<int> RetireLineageMemberAsync(KernelDb db, string tenant, string reference, string actor, int partition,
        long position, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_schedule_lineage" SET "Retired" = true
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND NOT "Retired"
                AND EXISTS (SELECT 1 FROM "elsa_engine_journal" WHERE "Actor" = {actor} AND "Partition" = {partition}
                    AND "Position" = {position} AND "Revision" = -1 AND "Entries" = '["delete"]')
            """, token);

    internal override Task BindOwnerModeAsync(KernelDb db, string expected, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_schedule_owner_mode" SET "ScheduleActor" = {expected} WHERE "Singleton" = 1 AND "ScheduleActor" IS NULL
            """, token);

    internal override Task<OwnerMode?> ReadOwnerModeAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQuery<OwnerMode>($"""
            SELECT "ScheduleActor" FROM "elsa_engine_schedule_owner_mode" WHERE "Singleton" = 1
            """).SingleOrDefaultAsync(token);

    internal override Task<StoredScheduleRoot?> FindRootAsync(KernelDb db, string tenant, string key, CancellationToken token) =>
        db.Database.SqlQuery<StoredScheduleRoot>($"""
            SELECT schedule."Key", schedule."Definition", schedule."Reference", schedule."ActorType", birth."Tenant" AS "BirthTenant",
                birth."Actor" AS "BirthActor", birth."Partition" AS "BirthPartition", birth."Creation" AS "BirthCreation",
                birth."Creator" AS "BirthCreator"
            FROM "elsa_engine_schedule" schedule
            LEFT JOIN "elsa_engine_root" birth ON birth."Reference" = schedule."Reference"
            WHERE schedule."Tenant" = {tenant} AND schedule."Key" = {key}
            """).SingleOrDefaultAsync(token);

    internal override Task<ScheduleControlMark?> ReadControlAsync(KernelDb db, string tenant, string key, CancellationToken token) =>
        db.Database.SqlQuery<ScheduleControlMark>($"""
            SELECT "Tenant", "Key", "Definition", "ActorType", "Revision", "Kind", "Fingerprint", "Reference"
            FROM "elsa_engine_schedule_control" WHERE "Tenant" = {tenant} AND "Key" = {key}
            """).SingleOrDefaultAsync(token);

    internal override Task<int> InsertControlAsync(KernelDb db, ScheduleControlMark next, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_schedule_control" ("Tenant", "Key", "Definition", "ActorType", "Revision", "Kind", "Fingerprint", "Reference")
            VALUES ({next.Tenant}, {next.Key}, {next.Definition}, {next.ActorType}, {next.Revision}, {next.Kind}, {next.Fingerprint}, {next.Reference})
            ON CONFLICT ("Tenant", "Key") DO NOTHING
            """, token);

    internal override Task<int> AdvanceControlAsync(KernelDb db, ScheduleControlMark next, ScheduleControlMark prior, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_schedule_control" SET "Revision" = {next.Revision}, "Kind" = {next.Kind},
                "Fingerprint" = {next.Fingerprint}, "Reference" = {next.Reference}
            WHERE "Tenant" = {next.Tenant} AND "Key" = {next.Key} AND "Definition" = {next.Definition} AND "ActorType" = {next.ActorType}
                AND "Revision" = {prior.Revision} AND "Revision" < {next.Revision} AND "Kind" = {prior.Kind}
                AND "Fingerprint" = {prior.Fingerprint} AND coalesce("Reference", '') = {prior.Reference ?? ""}
            """, token);

    internal override Task<StoredWorkflowBirth?> ReadOccurrenceBirthAsync(KernelDb db, string reference, bool confirmRetirement,
        CancellationToken token) =>
        db.Database.SqlQuery<StoredWorkflowBirth>($"""
            SELECT birth."Tenant", birth."Actor", birth."Partition", birth."Creation", birth."Creator", birth."Fingerprint",
                EXISTS (SELECT 1 FROM "elsa_engine_schedule_lineage" lineage WHERE lineage."Reference" = birth."Reference"
                    AND lineage."Tenant" = birth."Tenant" AND lineage."RootReference" = birth."Reference") AS "HasLineage",
                {confirmRetirement}
                AND EXISTS (
                    SELECT 1 FROM "elsa_engine_actor" instance
                    JOIN "elsa_engine_journal" tombstone ON tombstone."Actor" = instance."Id"
                        AND tombstone."Partition" = instance."Partition" AND tombstone."Revision" = -1
                    WHERE instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition"
                        AND instance."Tenant" = birth."Tenant" AND instance."Reference" = birth."Reference"
                        AND instance."Retired" AND tombstone."Entries" = '["delete"]')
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

/// <summary>The PostgreSQL schedule statements: the shared text, and children from a text array.</summary>
internal sealed class PostgresRootScheduleStatements : CommonRootScheduleStatements
{
    internal static readonly PostgresRootScheduleStatements Instance = new();

    private PostgresRootScheduleStatements() { }

    internal override Task<int> InsertLineageChildrenAsync(KernelDb db, string tenant, string rootReference, string[] childReferences,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_schedule_lineage" ("Tenant", "Reference", "RootReference", "Retired")
            SELECT {tenant}, reference, {rootReference}, false FROM unnest({childReferences}::text[]) AS children(reference)
            """, token);
}

/// <summary>The SQLite schedule statements: the shared text, and children from a JSON array.</summary>
internal sealed class SqliteRootScheduleStatements : CommonRootScheduleStatements
{
    internal static readonly SqliteRootScheduleStatements Instance = new();

    private SqliteRootScheduleStatements() { }

    internal override Task<int> InsertLineageChildrenAsync(KernelDb db, string tenant, string rootReference, string[] childReferences,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_schedule_lineage" ("Tenant", "Reference", "RootReference", "Retired")
            SELECT {tenant}, value, {rootReference}, false FROM json_each({DurableKeyJson.Write(childReferences)})
            """, token);
}
