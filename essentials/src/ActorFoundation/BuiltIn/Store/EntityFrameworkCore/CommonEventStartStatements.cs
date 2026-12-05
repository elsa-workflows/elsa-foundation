using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootPublicEventStarts;

namespace Kernel.EntityFramework;

/// <summary>
/// The public Event start statements PostgreSQL and SQLite share: both run the same text, bound to their own source by the
/// caller. Each engine supplies how it measures a start template, how it unpacks a JSON list of names, and its dispatch.
/// </summary>
internal abstract class CommonEventStartStatements : EventStartStatements
{
    /// <summary>The byte length of a registration's stored start template.</summary>
    private protected abstract string StartBytes { get; }

    /// <summary>A query of the text values in the JSON array bound at <paramref name="parameter"/>.</summary>
    private protected abstract string JsonValues(string parameter);

    internal override Task<int> DeleteStartAsync(KernelDb db, string tenant, string key, string wait,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            DELETE FROM "FoundationPublicEventStarts" WHERE "Tenant" = {tenant} AND "Key" = {key} AND "Wait" = {wait}
                AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    internal override Task<int> UpsertStartAsync(KernelDb db, string tenant, string key, string wait, string start, long retainedFrom,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventStarts"
                ("Tenant", "Key", "Wait", "Incarnation", "Start", "RetainFrom", "CatchAfter", "CatchThrough")
            SELECT {tenant}, {key}, {wait}, {Guid.NewGuid().ToString("N")}, {start}, {retainedFrom}, 0,
                coalesce((SELECT p."Ordinal" FROM "FoundationPublicEventPublications" p
                    WHERE p."Tenant" = {tenant} AND p."Key" = {key} ORDER BY p."Ordinal" DESC LIMIT 1), 0)
            FROM source WHERE "SourceReady"
            ON CONFLICT ("Tenant", "Key", "Wait") DO UPDATE
                SET "Incarnation" = excluded."Incarnation", "Start" = excluded."Start", "RetainFrom" = excluded."RetainFrom",
                    "CatchAfter" = excluded."CatchAfter", "CatchThrough" = excluded."CatchThrough"
                WHERE "FoundationPublicEventStarts"."Start" <> excluded."Start"
            """, bind), token);

    internal override Task<CaptureQuote> QuoteCaptureAsync(KernelDb db, string tenant, string key, int available,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), candidates AS MATERIALIZED (
                SELECT /*start-bytes*/ AS "Bytes" FROM "FoundationPublicEventStarts"
                WHERE "Tenant" = {tenant} AND "Key" = {key} AND (SELECT "SourceReady" FROM source)
                ORDER BY "Wait" LIMIT {available + 1}
            )
            SELECT source."SourceReady", (SELECT count(*) FROM candidates) AS "Count",
                (SELECT CAST(coalesce(sum("Bytes"), 0) AS BIGINT) FROM candidates) AS "Bytes"
            FROM source
            """;
        var quoteSql = FormattableStringFactory.Create(query.Format.Replace("/*start-bytes*/", StartBytes, StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.SqlQuery<CaptureQuote>(Bind(quoteSql, bind)).SingleAsync(token);
    }

    internal override Task<int> CaptureTargetsAsync(KernelDb db, string tenant, string key, string eventId, string publication,
        string? payload, bool escaped, Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventTargets"
                ("Tenant", "Publication", "Registration", "Key", "Wait", "EventId", "Start", "Payload", "PayloadEscaped")
            SELECT "Tenant", {publication}, "Incarnation", "Key", "Wait", {DurableKeyJson.Write(eventId)}, "Start", CAST({payload} AS TEXT), {escaped}
            FROM "FoundationPublicEventStarts"
            WHERE "Tenant" = {tenant} AND "Key" = {key} AND (SELECT "SourceReady" FROM source)
            ORDER BY "Wait"
            """, bind), token);

    internal override Task<List<CapturedStart>> ReadTargetsAsync(KernelDb db, string tenant, string publication,
        IReadOnlyList<string>? selectedRegistrations, Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            SELECT source."SourceReady", t."Registration", t."Key", t."Wait", t."EventId", t."Start", t."Payload", t."PayloadEscaped"
            FROM source LEFT JOIN "FoundationPublicEventTargets" t
                ON source."SourceReady" AND t."Tenant" = {tenant} AND t."Publication" = {publication} AND t."Reference" IS NULL
                /*selected-registrations*/
            ORDER BY t."Wait"
            """;
        var registered = selectedRegistrations is not null;
        var parameter = "{" + query.ArgumentCount + "}";
        var filter = registered ? $"""AND t."Registration" IN ({JsonValues(parameter)})""" : "";
        query = FormattableStringFactory.Create(query.Format.Replace("/*selected-registrations*/", filter, StringComparison.Ordinal),
            registered ? [.. query.GetArguments(), Json.Write(selectedRegistrations)] : query.GetArguments());
        return db.Database.SqlQuery<CapturedStart>(Bind(query, bind)).ToListAsync(token);
    }

    internal override Task<Issuer?> ReadIssuerAsync(KernelDb db, Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<Issuer>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            SELECT "Key", "Partitions" FROM "FoundationRootIssuer", source WHERE source."SourceReady"
            """, bind)).SingleOrDefaultAsync(token);

    internal override Task<MatchCandidate> FindMatchAsync(KernelDb db, string tenant, string key,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<MatchCandidate>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            SELECT source."SourceReady", found."Wait", CAST(NULL AS TEXT) AS "Registration", CAST(NULL AS BIGINT) AS "TemplateBytes"
            FROM source LEFT JOIN (
                SELECT "Wait" FROM "FoundationPublicEventStarts" WHERE "Tenant" = {tenant} AND "Key" = {key} LIMIT 1
            ) found ON source."SourceReady"
            """, bind)).SingleAsync(token);

    internal override Task<List<MatchCandidate>> ReadMatchPageAsync(KernelDb db, string tenant, string key, string? after,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        FormattableString select = $"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), candidates AS MATERIALIZED (
                SELECT "Wait", "Incarnation" AS "Registration", CAST(/*template-bytes*/ AS BIGINT) AS "TemplateBytes"
                FROM "FoundationPublicEventStarts"
                WHERE "Tenant" = {tenant} AND "Key" = {key} AND "Wait" > {after ?? ""}
                    AND (SELECT "SourceReady" FROM source)
                ORDER BY "Wait" LIMIT {InMemoryStore.ParkPageLimit}
            )
            SELECT source."SourceReady", candidates.* FROM source LEFT JOIN candidates ON true ORDER BY candidates."Wait"
            """;
        select = FormattableStringFactory.Create(select.Format.Replace("/*template-bytes*/", StartBytes, StringComparison.Ordinal), select.GetArguments());
        return db.Database.SqlQuery<MatchCandidate>(Bind(select, bind)).ToListAsync(token);
    }

    internal override Task<int> CaptureSelectedAsync(KernelDb db, RootPublicEventDispatch.Publication publication, List<string> waits,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var (text, escaped) = publication.Payload;
        var packed = Json.Write(waits);
        FormattableString write = $"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), selected AS (/*selected-waits*/)
            INSERT INTO "FoundationPublicEventTargets"
                ("Tenant", "Publication", "Registration", "Key", "Wait", "EventId", "Start", "Payload", "PayloadEscaped")
            SELECT r."Tenant", {publication.Occurrence}, r."Incarnation", r."Key", r."Wait", {DurableKeyJson.Write(publication.EventId)},
                r."Start", CAST({text} AS TEXT), {escaped}
            FROM selected JOIN "FoundationPublicEventStarts" r
                ON r."Tenant" = {publication.Tenant} AND r."Key" = {publication.Key} AND r."Wait" = selected.value
            CROSS JOIN source WHERE "SourceReady"
            ON CONFLICT ("Tenant", "Publication", "Registration") DO NOTHING
            """;
        var parameter = "{" + write.ArgumentCount + "}";
        write = FormattableStringFactory.Create(write.Format.Replace("/*selected-waits*/", JsonValues(parameter), StringComparison.Ordinal),
            [.. write.GetArguments(), packed]);
        return db.Database.ExecuteSqlInterpolatedAsync(Bind(write, bind), token);
    }

    internal override Task<CatchUpKey> FindCatchUpAsync(KernelDb db, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.SqlQuery<CatchUpKey>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), pending AS (
                SELECT "Tenant", "Key", "Wait", "Incarnation" AS "Registration"
                FROM "FoundationPublicEventStarts" WHERE "CatchAfter" < "CatchThrough"
                    AND (SELECT "SourceReady" FROM source)
                ORDER BY "Tenant", "Key", "Wait" LIMIT 1
            )
            SELECT source."SourceReady", pending.* FROM source LEFT JOIN pending ON true
            """, bind)).SingleAsync(token);

    internal override Task<CatchUpStep> ReadCatchUpStepAsync(KernelDb db, CatchUpKey target,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        // Limit the ordinal page before testing eligibility. A receipt-only span still advances the cursor.
        db.Database.SqlQuery<CatchUpStep>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), registration AS MATERIALIZED (
                SELECT "Incarnation" AS "Registration", "CatchAfter" AS "After", "CatchThrough" AS "Through", "RetainFrom"
                FROM "FoundationPublicEventStarts" WHERE "Tenant" = {target.Tenant} AND "Key" = {target.Key}
                    AND "Wait" = {target.Wait} AND "Incarnation" = {target.Registration}
                    AND "CatchAfter" < "CatchThrough" AND (SELECT "SourceReady" FROM source)
            ), page AS MATERIALIZED (
                SELECT p."Ordinal", p."KeepUntil", p."CleanupAt", p."Occurrence"
                FROM "FoundationPublicEventPublications" p, registration r
                WHERE p."Tenant" = {target.Tenant} AND p."Key" = {target.Key}
                    AND p."Ordinal" > r."After" AND p."Ordinal" <= r."Through"
                ORDER BY p."Ordinal" LIMIT {InMemoryStore.ParkPageLimit}
            ), publication AS (
                SELECT p."Ordinal", p."KeepUntil", p."Occurrence" FROM page p, registration r
                WHERE p."KeepUntil" >= r."RetainFrom" AND p."CleanupAt" = p."KeepUntil"
                ORDER BY p."Ordinal" LIMIT 1
            )
            SELECT source."SourceReady", r."Registration", r."After", r."Through", p.*,
                (SELECT max("Ordinal") FROM page) AS "PageEnd"
            FROM source LEFT JOIN registration r ON true LEFT JOIN publication p ON true
            """, bind)).SingleAsync(token);

    internal override Task<int> CaptureCatchUpAsync(KernelDb db, CatchUpKey target, long? ordinal, string registration,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventTargets"
                ("Tenant", "Publication", "Registration", "Key", "Wait", "EventId", "Start", "Payload", "PayloadEscaped")
            SELECT p."Tenant", p."Occurrence", r."Incarnation", p."Key", r."Wait", p."EventId", r."Start", p."Payload", p."PayloadEscaped"
            FROM "FoundationPublicEventPublications" p
            JOIN "FoundationPublicEventStarts" r ON r."Tenant" = p."Tenant" AND r."Key" = p."Key"
            WHERE p."Tenant" = {target.Tenant} AND p."Key" = {target.Key} AND p."Ordinal" = {ordinal}
                AND r."Wait" = {target.Wait} AND r."Incarnation" = {registration}
                AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    internal override Task<int> AdvanceCatchUpAsync(KernelDb db, CatchUpKey target, string registration, long? after, long? through,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            UPDATE "FoundationPublicEventStarts" SET "CatchAfter" = {through}
            WHERE "Tenant" = {target.Tenant} AND "Key" = {target.Key} AND "Wait" = {target.Wait} AND "Incarnation" = {registration}
                AND "CatchAfter" = {after} AND (SELECT "SourceReady" FROM source)
            """, bind), token);
}

/// <summary>
/// The PostgreSQL public Event start statements: the shared text, octet_length and jsonb for templates and name lists, the
/// source reread after an unchanged registration, and one batched statement each for the births, the inputs and the bound intents.
/// </summary>
internal sealed class PostgresEventStartStatements : CommonEventStartStatements
{
    internal static readonly PostgresEventStartStatements Instance = new();

    private PostgresEventStartStatements() { }

    private protected override string StartBytes => """octet_length("Start")""";

    private protected override string JsonValues(string parameter) => $"SELECT value FROM jsonb_array_elements_text({parameter}::jsonb)";

    internal override Task<bool> IsSourceReadyAsync(KernelDb db, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.SqlQuery<bool>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            SELECT "SourceReady" AS "Value" FROM source
            """, bind)).SingleAsync(token);

    internal override async Task DispatchAsync(KernelDb db, string tenant, string publication, List<PreparedStart> starts,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var references = starts.Select(start => start.Reference).ToArray();
        RequireSource(await db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
                WITH source AS MATERIALIZED (/*public-event-start-source*/)
                INSERT INTO "FoundationRootBirths" ("Tenant","Reference","Actor","Partition","Creation","Creator","Fingerprint")
                SELECT {tenant}, item.reference, item.actor, item.partition, 1, item.creator, item.fingerprint
                FROM unnest({references}::text[], {starts.Select(s => s.Actor.Id).ToArray()}::text[],
                    {starts.Select(s => s.Actor.Partition).ToArray()}::integer[], {starts.Select(s => s.Creator.Id).ToArray()}::text[],
                    {starts.Select(s => s.Fingerprint).ToArray()}::text[]) AS item(reference, actor, partition, creator, fingerprint)
                CROSS JOIN source WHERE "SourceReady"
                """, bind), token) == starts.Count);

        // WITH ORDINALITY gives each creator the earlier sequence, without a database round trip per target.
        var messages = starts.SelectMany(start => new[] { (start.Actor, Input: start.Creator), (start.Actor, Input: start.Event) }).ToArray();
        RequireSource(await db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
                WITH source AS MATERIALIZED (/*public-event-start-source*/)
                INSERT INTO "Messages" ("Id","InboxScope","Target","Partition","Kind","Due","Payload","Start","Done","Seen",
                    "Attempts","Trial","JobGeneration","KeepUntil","ReplyTo")
                SELECT item.id, item.scope, item.actor, item.partition, item.kind, 0, item.payload, item.header, false, 0, 0, 0, 0, item.keep, item.reply
                FROM unnest({messages.Select(m => m.Input.Id).ToArray()}::text[], {messages.Select(m => m.Input.Scope).ToArray()}::bigint[],
                    {messages.Select(m => m.Actor.Id).ToArray()}::text[], {messages.Select(m => m.Actor.Partition).ToArray()}::integer[],
                    {messages.Select(m => m.Input.Kind).ToArray()}::text[], {messages.Select(m => m.Input.Header).ToArray()}::text[],
                    {messages.Select(m => m.Input.Payload).ToArray()}::text[], {messages.Select(m => m.Input.KeepUntil).ToArray()}::bigint[],
                    {messages.Select(m => m.Input.ReplyTo).ToArray()}::text[])
                WITH ORDINALITY AS item(id, scope, actor, partition, kind, header, payload, keep, reply, position)
                CROSS JOIN source WHERE "SourceReady" ORDER BY item.position
                """, bind), token) == messages.Length);
        RequireSource(await db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
                WITH source AS MATERIALIZED (/*public-event-start-source*/)
                UPDATE "FoundationPublicEventTargets" target SET "Reference" = item.reference
                FROM unnest({starts.Select(s => s.Registration).ToArray()}::text[], {references}::text[]) AS item(registration, reference), source
                WHERE target."Tenant" = {tenant} AND target."Publication" = {publication} AND target."Registration" = item.registration
                    AND target."Reference" IS NULL AND source."SourceReady"
                """, bind), token) == starts.Count);
    }
}

/// <summary>
/// The SQLite public Event start statements: the shared text, blob length and json_each for templates and name lists, a
/// source that is always ready, and the SQLite admission enqueue for each start's birth and inputs.
/// </summary>
internal sealed class SqliteEventStartStatements : CommonEventStartStatements
{
    internal static readonly SqliteEventStartStatements Instance = new();

    private SqliteEventStartStatements() { }

    private protected override string StartBytes => """length(CAST("Start" AS BLOB))""";

    private protected override string JsonValues(string parameter) => $"SELECT value FROM json_each({parameter})";

    internal override Task<bool> IsSourceReadyAsync(KernelDb db, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) => Task.FromResult(true);

    internal override async Task DispatchAsync(KernelDb db, string tenant, string publication, List<PreparedStart> starts,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        foreach (var start in starts)
        {
            RequireSource(await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FoundationRootBirths" ("Tenant","Reference","Actor","Partition","Creation","Creator","Fingerprint")
                VALUES ({tenant}, {start.Reference}, {start.Actor.Id}, {start.Actor.Partition}, 1, {start.Creator.Id}, {start.Fingerprint})
                """, token) == 1);
            // Both messages name the same life. The creator gets the earlier sequence.
            await EnqueueAsync(start.Creator);
            await EnqueueAsync(start.Event);
            RequireSource(await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "FoundationPublicEventTargets" SET "Reference" = {start.Reference}
                WHERE "Tenant" = {tenant} AND "Publication" = {publication} AND "Registration" = {start.Registration} AND "Reference" IS NULL
                """, token) == 1);

            Task EnqueueAsync(StoredInput row) =>
                SqliteRootAdmission.EnqueueAsync(db, start.Actor.Id, start.Actor.Partition, row.Id, row.Scope, row.Kind,
                    row.Header, row.Payload, null, row.KeepUntil, row.ReplyTo, token);
        }
    }
}
