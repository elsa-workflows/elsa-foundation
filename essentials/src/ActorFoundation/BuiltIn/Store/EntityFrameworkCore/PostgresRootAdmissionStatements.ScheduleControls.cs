using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal static async Task LockScheduleControlsAsync(KernelDb db, CancellationToken token)
    {
        try { await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "FoundationScheduleControls" IN ROW EXCLUSIVE MODE""", token); }
        catch (Npgsql.PostgresException error) when (IsUnavailableSelectedSchema(error))
        {
            throw new StoreFormatException("The qualified schedule controls are unreadable.", error);
        }
        await RootScheduleControls.RequirePostgresDefinitionsAsync(db, token);
    }

    internal static Task LockScheduleControlIdentityAsync(KernelDb db, string lockIdentity, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""SELECT pg_advisory_xact_lock(hashtextextended({lockIdentity}, 0))""", token);

    internal static Task<int> EnqueueScheduleControlEnvelopeAsync(KernelDb db, string tenant, ScheduleControlIntent intent, string actorType,
        string reference, (string Id, string Header, string? Payload, string Kind) envelope, Func<FormattableString, FormattableString> bind,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(bind($"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            INSERT INTO "Messages" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start",
                "Done", "Seen", "Attempts", "Trial", "JobGeneration", "KeepUntil")
            SELECT {envelope.Id}, {InboxKey.FoundationOccurrenceScope}, b."Actor", b."Partition", {envelope.Kind}, 0,
                {envelope.Payload}, {envelope.Header}, false, 0, 0, 0, 0,
                floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {RootScheduleControls.InboxRetentionMilliseconds}
            FROM source, "FoundationScheduleRoots" s
            JOIN "FoundationRootBirths" b ON b."Reference" = s."Reference" AND b."Tenant" = s."Tenant"
            WHERE source."SourceReady" AND s."Tenant" = {tenant} AND s."Key" = {intent.Key.Key} AND s."Definition" = {intent.Key.Definition}
                AND s."ActorType" = {actorType} AND s."Reference" = {reference} AND b."Creation" = 1
            """), token);

    internal static FormattableString WithScheduleControlSource(FormattableString sql, PinnedRootSource pin) =>
        WithAdmissionSource(sql, pin, "/*schedule-source*/", 4,
            """('"FoundationScheduleControls"'), ('"FoundationScheduleRoots"'), ('"FoundationRootBirths"'), ('"Messages"')""");

    internal static async Task<ScheduleWrite> InsertScheduledBirthAsync(KernelDb db, string tenant, ScheduledWorkflowBirth birth,
        string header, string? payload, Func<FormattableString, FormattableString> bind, CancellationToken token)
    {
        var creator = birth.Creator;
        FormattableString write = $"""
            /* accepted schedule occurrence */
            WITH source AS MATERIALIZED (/*schedule-source*/), birth AS (
                INSERT INTO "FoundationRootBirths" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
                SELECT {tenant}, {birth.Reference}, {creator.Target.Id}, {creator.Target.Partition}, 1, {creator.InboxKey.Id}, {birth.Fingerprint}
                FROM source WHERE "SourceReady" ON CONFLICT DO NOTHING
                RETURNING "Tenant", "Reference", "Actor", "Partition", "Creator"
            )/*lineage-insert*/, creator AS (
                INSERT INTO "Messages" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start",
                    "Done", "Seen", "Attempts", "Trial", "JobGeneration")
                SELECT birth."Creator", 0, birth."Actor", birth."Partition", {creator.Kind}, 0, {payload}::text, {header},
                    false, 0, 0, 0, 0 FROM birth RETURNING "Id"
            )
            SELECT source."SourceReady", EXISTS (SELECT 1 FROM birth) AS "Claimed",
                EXISTS (SELECT 1 FROM creator) /*lineage-check*/ AS "Enqueued" FROM source
            """;
        write = System.Runtime.CompilerServices.FormattableStringFactory.Create(write.Format
            .Replace("/*lineage-insert*/", db.UsesRootScheduleLineage ? """
                , lineage AS (
                    INSERT INTO "FoundationScheduleLineage" ("Tenant", "Reference", "RootReference", "Retired")
                    SELECT "Tenant", "Reference", "Reference", false FROM birth RETURNING "Reference")
                """ : "", StringComparison.Ordinal)
            .Replace("/*lineage-check*/", db.UsesRootScheduleLineage ? "AND EXISTS (SELECT 1 FROM lineage)" : "", StringComparison.Ordinal),
            write.GetArguments());
        return (await db.Database.SqlQuery<ScheduleWrite>(bind(write)).ToListAsync(token)).Single();
    }

    internal static FormattableString BindOccurrenceSource(FormattableString query, PinnedRootSource pin, bool lineage, bool retirement = false)
    {
        var tables = """('"FoundationScheduleRoots"'), ('"FoundationRootBirths"'), ('"Messages"')""";
        if (retirement) tables += """, ('"Instances"'), ('"Journal"')""";
        if (lineage) tables += """, ('"FoundationScheduleLineage"')""";
        return WithAdmissionSource(query, pin, "/*schedule-source*/", 3 + (retirement ? 2 : 0) + (lineage ? 1 : 0), tables);
    }

    internal override Task LockScheduleControlSourcesAsync(KernelDb db, CancellationToken token) => LockScheduleControlsAsync(db, token);

    internal override Task LockScheduleControlAsync(KernelDb db, string lockIdentity, CancellationToken token) =>
        LockScheduleControlIdentityAsync(db, lockIdentity, token);

    internal override Task<int> EnqueueScheduleControlAsync(KernelDb db, string tenant, ScheduleControlIntent intent, string actorType,
        string reference, (string Id, string Header, string? Payload, string Kind) envelope, Func<FormattableString, FormattableString> bind,
        CancellationToken token) => EnqueueScheduleControlEnvelopeAsync(db, tenant, intent, actorType, reference, envelope, bind, token);

    internal override FormattableString BindScheduleControlSource(FormattableString sql, RootSource pin) =>
        WithScheduleControlSource(sql, Pin(pin)!);

    internal override Task<ScheduleWrite> WriteScheduledBirthAsync(KernelDb db, string tenant, ScheduledWorkflowBirth birth, string header,
        string? payload, Func<FormattableString, FormattableString> bind, CancellationToken token) =>
        InsertScheduledBirthAsync(db, tenant, birth, header, payload, bind, token);

    internal override FormattableString BindOccurrenceRootSource(FormattableString query, RootSource pin, bool lineage, bool retirement = false) =>
        BindOccurrenceSource(query, Pin(pin)!, lineage, retirement);
}
