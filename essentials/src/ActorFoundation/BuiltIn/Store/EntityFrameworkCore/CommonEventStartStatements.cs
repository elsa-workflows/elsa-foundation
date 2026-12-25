using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootPublicEventStarts;

namespace Kernel.EntityFramework;

/// <summary>
/// The public Event start statements PostgreSQL and SQLite share: both run the same text. Each engine supplies how it measures a start template, how it unpacks a JSON list of names, and its dispatch.
/// </summary>
internal abstract class CommonEventStartStatements : EventStartStatements
{
    /// <summary>The byte length of a registration's stored start template.</summary>
    private protected abstract string StartBytes { get; }

    /// <summary>A query of the text values in the JSON array bound at <paramref name="parameter"/>.</summary>
    private protected abstract string JsonValues(string parameter);

    internal override Task<int> DeleteStartAsync(KernelDb db, string tenant, string key, string wait, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "elsa_engine_event_start_wait" WHERE "Tenant" = {tenant} AND "Key" = {key} AND "Wait" = {wait}
            """, token);

    internal override Task<int> UpsertStartAsync(KernelDb db, string tenant, string key, string wait, string start, long retainedFrom, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_start_wait"
                ("Tenant", "Key", "Wait", "Incarnation", "Start", "RetainFrom", "CatchAfter", "CatchThrough")
            VALUES ({tenant}, {key}, {wait}, {Guid.NewGuid().ToString("N")}, {start}, {retainedFrom}, 0,
                (SELECT p."Ordinal" FROM "elsa_engine_event_publication" p
                    WHERE p."Tenant" = {tenant} AND p."Key" = {key} ORDER BY p."Ordinal" DESC LIMIT 1))
            ON CONFLICT ("Tenant", "Key", "Wait") DO UPDATE
                SET "Incarnation" = excluded."Incarnation", "Start" = excluded."Start", "RetainFrom" = excluded."RetainFrom",
                    "CatchAfter" = excluded."CatchAfter", "CatchThrough" = excluded."CatchThrough"
                WHERE "elsa_engine_event_start_wait"."Start" <> excluded."Start"
            """, token);

    internal override Task<CaptureQuote> QuoteCaptureAsync(KernelDb db, string tenant, string key, int available, CancellationToken token)
    {
        FormattableString query = $"""
            WITH candidates AS MATERIALIZED (
                SELECT /*start-bytes*/ AS "Bytes" FROM "elsa_engine_event_start_wait"
                WHERE "Tenant" = {tenant} AND "Key" = {key}
                ORDER BY "Wait" LIMIT {available + 1}
            )
            SELECT (SELECT count(*) FROM candidates) AS "Count",
                (SELECT CAST(coalesce(sum("Bytes"), 0) AS BIGINT) FROM candidates) AS "Bytes"
            """;
        var quoteSql = FormattableStringFactory.Create(query.Format.Replace("/*start-bytes*/", StartBytes, StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.SqlQuery<CaptureQuote>(quoteSql).SingleAsync(token);
    }

    internal override Task<int> CaptureTargetsAsync(KernelDb db, string tenant, string key, string eventId, string publication,
        string? payload, bool escaped, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_target"
                ("Tenant", "Publication", "Registration", "Key", "Wait", "EventId", "Start", "Payload", "PayloadEscaped")
            SELECT "Tenant", {publication}, "Incarnation", "Key", "Wait", {DurableKeyJson.Write(eventId)}, "Start", CAST({payload} AS TEXT), {escaped}
            FROM "elsa_engine_event_start_wait"
            WHERE "Tenant" = {tenant} AND "Key" = {key}
            ORDER BY "Wait"
            """, token);

    internal override Task<List<CapturedStart>> ReadTargetsAsync(KernelDb db, string tenant, string publication,
        IReadOnlyList<string>? selectedRegistrations, CancellationToken token)
    {
        FormattableString query = $"""
            SELECT t."Registration", t."Key", t."Wait", t."EventId", t."Start", t."Payload", t."PayloadEscaped"
            FROM "elsa_engine_event_target" t
            WHERE t."Tenant" = {tenant} AND t."Publication" = {publication} AND t."Reference" IS NULL
                /*selected-registrations*/
            ORDER BY t."Wait"
            """;
        var registered = selectedRegistrations is not null;
        var parameter = "{" + query.ArgumentCount + "}";
        var filter = registered ? $"""AND t."Registration" IN ({JsonValues(parameter)})""" : "";
        query = FormattableStringFactory.Create(query.Format.Replace("/*selected-registrations*/", filter, StringComparison.Ordinal),
            registered ? [.. query.GetArguments(), Json.Write(selectedRegistrations)] : query.GetArguments());
        return db.Database.SqlQuery<CapturedStart>(query).ToListAsync(token);
    }

    internal override Task<Issuer?> ReadIssuerAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQuery<Issuer>($"""
            SELECT "Key", "PartitionCount" FROM "elsa_engine_reference_issuer"
            """).SingleOrDefaultAsync(token);

    internal override Task<bool> HasMatchAsync(KernelDb db, string tenant, string key, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "elsa_engine_event_start_wait" WHERE "Tenant" = {tenant} AND "Key" = {key}) AS "Value"
            """).SingleAsync(token);

    internal override Task<List<MatchCandidate>> ReadMatchPageAsync(KernelDb db, string tenant, string key, string? after, CancellationToken token)
    {
        FormattableString select = $"""
            SELECT "Wait", "Incarnation" AS "Registration", CAST(/*template-bytes*/ AS BIGINT) AS "TemplateBytes"
            FROM "elsa_engine_event_start_wait"
            WHERE "Tenant" = {tenant} AND "Key" = {key} AND "Wait" > {after ?? ""}
            ORDER BY "Wait" LIMIT {InMemoryStore.ParkPageLimit}
            """;
        select = FormattableStringFactory.Create(select.Format.Replace("/*template-bytes*/", StartBytes, StringComparison.Ordinal), select.GetArguments());
        return db.Database.SqlQuery<MatchCandidate>(select).ToListAsync(token);
    }

    internal override Task<int> CaptureSelectedAsync(KernelDb db, RootPublicEventDispatch.Publication publication, List<string> waits, CancellationToken token)
    {
        var (text, escaped) = publication.Payload;
        var packed = Json.Write(waits);
        FormattableString write = $"""
            WITH selected AS (/*selected-waits*/)
            INSERT INTO "elsa_engine_event_target"
                ("Tenant", "Publication", "Registration", "Key", "Wait", "EventId", "Start", "Payload", "PayloadEscaped")
            SELECT r."Tenant", {publication.Occurrence}, r."Incarnation", r."Key", r."Wait", {DurableKeyJson.Write(publication.EventId)},
                r."Start", CAST({text} AS TEXT), {escaped}
            FROM selected JOIN "elsa_engine_event_start_wait" r
                ON r."Tenant" = {publication.Tenant} AND r."Key" = {publication.Key} AND r."Wait" = selected.value
            WHERE true
            ON CONFLICT ("Tenant", "Publication", "Registration") DO NOTHING
            """;
        var parameter = "{" + write.ArgumentCount + "}";
        write = FormattableStringFactory.Create(write.Format.Replace("/*selected-waits*/", JsonValues(parameter), StringComparison.Ordinal),
            [.. write.GetArguments(), packed]);
        return db.Database.ExecuteSqlInterpolatedAsync(write, token);
    }

    internal override Task<CatchUpKey?> FindCatchUpAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQuery<CatchUpKey>($"""
            SELECT "Tenant", "Key", "Wait", "Incarnation" AS "Registration"
            FROM "elsa_engine_event_start_wait" WHERE "CatchThrough" IS NOT NULL
            ORDER BY "Tenant", "Key", "Wait" LIMIT 1
            """).SingleOrDefaultAsync(token);

    internal override Task<CatchUpStep?> ReadCatchUpStepAsync(KernelDb db, CatchUpKey target, CancellationToken token) =>
        // Limit the ordinal page before testing eligibility. A receipt-only span still advances the cursor.
        db.Database.SqlQuery<CatchUpStep>($"""
            WITH registration AS MATERIALIZED (
                SELECT "Incarnation" AS "Registration", "CatchAfter" AS "After", "CatchThrough" AS "Through", "RetainFrom"
                FROM "elsa_engine_event_start_wait" WHERE "Tenant" = {target.Tenant} AND "Key" = {target.Key}
                    AND "Wait" = {target.Wait} AND "Incarnation" = {target.Registration}
                    AND "CatchThrough" IS NOT NULL
            ), page AS MATERIALIZED (
                SELECT p."Ordinal", p."KeepUntil", p."CleanupAt", p."Occurrence"
                FROM "elsa_engine_event_publication" p, registration r
                WHERE p."Tenant" = {target.Tenant} AND p."Key" = {target.Key}
                    AND p."Ordinal" > r."After" AND p."Ordinal" <= r."Through"
                ORDER BY p."Ordinal" LIMIT {InMemoryStore.ParkPageLimit}
            ), publication AS (
                SELECT p."Ordinal", p."KeepUntil", p."Occurrence" FROM page p, registration r
                WHERE p."KeepUntil" >= r."RetainFrom" AND p."CleanupAt" = p."KeepUntil"
                ORDER BY p."Ordinal" LIMIT 1
            )
            SELECT r."Registration", r."After", r."Through", p.*,
                (SELECT max("Ordinal") FROM page) AS "PageEnd"
            FROM registration r LEFT JOIN publication p ON true
            """).SingleOrDefaultAsync(token);

    internal override Task<int> CaptureCatchUpAsync(KernelDb db, CatchUpKey target, long? ordinal, string registration, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_target"
                ("Tenant", "Publication", "Registration", "Key", "Wait", "EventId", "Start", "Payload", "PayloadEscaped")
            SELECT p."Tenant", p."Occurrence", r."Incarnation", p."Key", r."Wait", p."EventId", r."Start", p."Payload", p."PayloadEscaped"
            FROM "elsa_engine_event_publication" p
            JOIN "elsa_engine_event_start_wait" r ON r."Tenant" = p."Tenant" AND r."Key" = p."Key"
            WHERE p."Tenant" = {target.Tenant} AND p."Key" = {target.Key} AND p."Ordinal" = {ordinal}
                AND r."Wait" = {target.Wait} AND r."Incarnation" = {registration}
            """, token);

    internal override Task<int> AdvanceCatchUpAsync(KernelDb db, CatchUpKey target, string registration, long? after, long? through, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_event_start_wait" SET "CatchAfter" = {through},
                "CatchThrough" = CASE WHEN "CatchThrough" > {through} THEN "CatchThrough" END
            WHERE "Tenant" = {target.Tenant} AND "Key" = {target.Key} AND "Wait" = {target.Wait} AND "Incarnation" = {registration}
                AND "CatchAfter" = {after}
            """, token);
}

/// <summary>
/// The PostgreSQL public Event start statements: the shared text, octet_length and jsonb for templates and name lists, and
/// one batched statement each for the births, the inputs and the bound intents.
/// </summary>
internal sealed class PostgresEventStartStatements : CommonEventStartStatements
{
    internal static readonly PostgresEventStartStatements Instance = new();

    private PostgresEventStartStatements() { }

    private protected override string StartBytes => """octet_length("Start")""";

    private protected override string JsonValues(string parameter) => $"SELECT value FROM jsonb_array_elements_text({parameter}::jsonb)";

    internal override async Task DispatchAsync(KernelDb db, string tenant, string publication, List<PreparedStart> starts, CancellationToken token)
    {
        var references = starts.Select(start => start.Reference).ToArray();
        RequireWritten(await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_root" ("Tenant","Reference","Actor","Partition","Creation","Creator","Fingerprint")
                SELECT {tenant}, item.reference, item.actor, item.partition, 1, item.creator, item.fingerprint
                FROM unnest({references}::text[], {starts.Select(s => s.Actor.Id).ToArray()}::text[],
                    {starts.Select(s => s.Actor.Partition).ToArray()}::integer[], {starts.Select(s => s.Creator.Id).ToArray()}::text[],
                    {starts.Select(s => s.Fingerprint).ToArray()}::text[]) AS item(reference, actor, partition, creator, fingerprint)
                """, token) == starts.Count);

        // WITH ORDINALITY gives each creator the earlier sequence, without a database round trip per target.
        var messages = starts.SelectMany(start => new[] { (start.Actor, Input: start.Creator), (start.Actor, Input: start.Event) }).ToArray();
        RequireWritten(await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_message" ("Id","InboxScope","Target","Partition","Kind","Due","Payload","Start","Done","Seen",
                    "Attempts","Trial","JobGeneration","KeepUntil","ReplyTo")
                SELECT item.id, item.scope, item.actor, item.partition, item.kind, 0, item.payload, item.header, false, 0, 0, 0, 0, item.keep, item.reply
                FROM unnest({messages.Select(m => m.Input.Id).ToArray()}::text[], {messages.Select(m => m.Input.Scope).ToArray()}::bigint[],
                    {messages.Select(m => m.Actor.Id).ToArray()}::text[], {messages.Select(m => m.Actor.Partition).ToArray()}::integer[],
                    {messages.Select(m => m.Input.Kind).ToArray()}::text[], {messages.Select(m => m.Input.Header).ToArray()}::text[],
                    {messages.Select(m => m.Input.Payload).ToArray()}::text[], {messages.Select(m => m.Input.KeepUntil).ToArray()}::bigint[],
                    {messages.Select(m => m.Input.ReplyTo).ToArray()}::text[])
                WITH ORDINALITY AS item(id, scope, actor, partition, kind, header, payload, keep, reply, position) ORDER BY item.position
                """, token) == messages.Length);
        RequireWritten(await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "elsa_engine_event_target" target SET "Reference" = item.reference
                FROM unnest({starts.Select(s => s.Registration).ToArray()}::text[], {references}::text[]) AS item(registration, reference)
                WHERE target."Tenant" = {tenant} AND target."Publication" = {publication} AND target."Registration" = item.registration
                    AND target."Reference" IS NULL
                """, token) == starts.Count);
    }
}

/// <summary>
/// The SQLite public Event start statements: the shared text, blob length and json_each for templates and name lists, and
/// the SQLite admission enqueue for each start's birth and inputs.
/// </summary>
internal sealed class SqliteEventStartStatements : CommonEventStartStatements
{
    internal static readonly SqliteEventStartStatements Instance = new();

    private SqliteEventStartStatements() { }

    private protected override string StartBytes => """length(CAST("Start" AS BLOB))""";

    private protected override string JsonValues(string parameter) => $"SELECT value FROM json_each({parameter})";

    internal override async Task DispatchAsync(KernelDb db, string tenant, string publication, List<PreparedStart> starts, CancellationToken token)
    {
        foreach (var start in starts)
        {
            RequireWritten(await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_root" ("Tenant","Reference","Actor","Partition","Creation","Creator","Fingerprint")
                VALUES ({tenant}, {start.Reference}, {start.Actor.Id}, {start.Actor.Partition}, 1, {start.Creator.Id}, {start.Fingerprint})
                """, token) == 1);
            // Both messages name the same life. The creator gets the earlier sequence.
            await EnqueueAsync(start.Creator);
            await EnqueueAsync(start.Event);
            RequireWritten(await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "elsa_engine_event_target" SET "Reference" = {start.Reference}
                WHERE "Tenant" = {tenant} AND "Publication" = {publication} AND "Registration" = {start.Registration} AND "Reference" IS NULL
                """, token) == 1);

            Task EnqueueAsync(StoredInput row) =>
                SqliteRootAdmission.EnqueueAsync(db, start.Actor.Id, start.Actor.Partition, row.Id, row.Scope, row.Kind,
                    row.Header, row.Payload, null, row.KeepUntil, row.ReplyTo, token);
        }
    }
}
