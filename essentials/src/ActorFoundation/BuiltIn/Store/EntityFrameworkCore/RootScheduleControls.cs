using System.Globalization;
using System.Text.Json;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed record ScheduleControlIntent(ScheduleRootKey Key, long Revision, ScheduleControlKind Kind, string? SetHeader)
{
    private const string RecurringEventDefinition = "@recurring-event";
    private const string RecurringEventPrefix = "recurring-event/";

    internal static ScheduleControlIntent Managed(string definition, string scheduleKey, long revision,
        ScheduleControlKind kind, string? setHeader)
    {
        if (scheduleKey?.StartsWith(RecurringEventPrefix, StringComparison.Ordinal) == true)
            throw new ArgumentException("The control identity belongs to standalone recurring events.", nameof(scheduleKey));
        return new(new(definition, scheduleKey), revision, kind, setHeader);
    }

    internal static ScheduleControlIntent RecurringEvent(string eventKey, long revision, ScheduleControlKind kind, string? setHeader) =>
        new(new(RecurringEventDefinition, RecurringEventKey(eventKey)), revision, kind, setHeader);

    private static string RecurringEventKey(string eventKey)
    {
        ArgumentNullException.ThrowIfNull(eventKey);
        var separator = eventKey.IndexOf(':');
        if (separator <= 0 || separator == eventKey.Length - 1 || !FoundationMetadataLimits.FitsLiveWaitName(eventKey) ||
            eventKey[..separator].Any(char.IsWhiteSpace))
            throw new ArgumentException("A recurring event requires an ordinary qualified event key.", nameof(eventKey));
        return RecurringEventPrefix + FoundationRootCreator.OperationDigest(eventKey);
    }

    internal void Validate()
    {
        Key.Validate();
        var recurringEvent = Key.Key.StartsWith(RecurringEventPrefix, StringComparison.Ordinal);
        if (recurringEvent && (Key.Definition != RecurringEventDefinition ||
            !FoundationRootCreator.IsGeneratedReference(Key.Key[RecurringEventPrefix.Length..])))
            throw new ArgumentException("Invalid recurring event control identity.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Revision);
        if (Kind == ScheduleControlKind.Stop && SetHeader is null) return;
        if (Kind != ScheduleControlKind.Set || SetHeader is null ||
            !FoundationMetadataLimits.FitsContent(SetHeader, FoundationMetadataLimits.TypeDataBytes))
            throw new ArgumentException("Invalid schedule control header.", nameof(SetHeader));

        using var document = JsonDocument.Parse(SetHeader, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (document.RootElement is not { ValueKind: JsonValueKind.Object } header ||
            !header.TryGetProperty("Revision", out var revision) || revision.ValueKind != JsonValueKind.Number ||
            !revision.TryGetInt64(out var value) || value != Revision ||
            !header.TryGetProperty("Schedule", out var schedule) || schedule.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("The schedule header does not match its control revision.", nameof(SetHeader));

        if (recurringEvent)
        {
            if (header.TryGetProperty("Authority", out _) || header.TryGetProperty("Continuity", out _) ||
                header.TryGetProperty("Cutover", out _) ||
                !header.TryGetProperty("StartKey", out var key) || key.ValueKind != JsonValueKind.String ||
                RecurringEventKey(key.GetString()!) != Key.Key)
                throw new ArgumentException("The recurring event header does not match its event key.", nameof(SetHeader));
        }
        else if (!header.TryGetProperty("Authority", out var authority) || authority.ValueKind != JsonValueKind.String ||
                 string.IsNullOrWhiteSpace(authority.GetString()))
            throw new ArgumentException("A managed schedule header requires publication authority.", nameof(SetHeader));
    }

    internal string KindName => Kind == ScheduleControlKind.Set ? "set" : "stop";
    internal string MessageKind => Kind == ScheduleControlKind.Set ? "schedule.set" : "schedule.stop";
    internal string Operation => "schedule-control/" + Revision.ToString(CultureInfo.InvariantCulture);
    internal string Payload => SetHeader ?? Json.Write(new { Revision });
    internal string Fingerprint(string tenant, string actorType) =>
        FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new { tenant, actorType, Key.Definition, Key.Key, Revision, KindName, SetHeader }));

    internal (string Id, string Header, string? Payload, string Kind) Encode(string tenant, string actorType, string reference)
    {
        var metadata = new StoredScheduleControl(tenant, actorType, Key.Definition, Key.Key, Revision, Kind, Fingerprint(tenant, actorType));
        var (header, body, kind) = EncodeDirect(Operation, 1, MessageKind, Payload, null, held: false, scheduleControl: metadata);
        if (!FitsEnvelope(header, body))
            throw new Kernel.Durable.MetadataLimitExceeded(nameof(SetHeader), EfStore.RootContentBytes);
        return ($"{reference}/{FoundationRootCreator.OperationDigest(Operation)}/{Guid.NewGuid():N}", header, body, kind);
    }
}

internal static class RootScheduleControls
{
    internal const string Table = "FoundationScheduleControls";
    internal const long InboxRetentionMilliseconds = 3_600_000;

    internal static string Columns(bool sqlite)
    {
        var text = sqlite ? "TEXT COLLATE BINARY" : """text COLLATE "C" """;
        var revision = sqlite ? "INTEGER" : "bigint";
        return $"""
            "Tenant" {text} NOT NULL,
            "Key" {text} NOT NULL,
            "Definition" {text} NOT NULL,
            "ActorType" {text} NOT NULL,
            "Revision" {revision} NOT NULL,
            "Kind" {text} NOT NULL,
            "Fingerprint" {text} NOT NULL,
            "Reference" {text} REFERENCES "FoundationScheduleRoots" ("Reference") DEFERRABLE INITIALLY DEFERRED,
            PRIMARY KEY ("Tenant", "Key")
            """;
    }

    internal static async Task InstallPostgresAsync(KernelDb db, CancellationToken token)
    {
        await db.Database.ExecuteSqlRawAsync($"""CREATE TABLE IF NOT EXISTS "{Table}" ({Columns(sqlite: false)})""", token);
        await RequirePostgresDefinitionsAsync(db, token);
    }

    internal static async Task RequirePostgresDefinitionsAsync(KernelDb db, CancellationToken token)
    {
        var valid = await db.Database.SqlQueryRaw<bool>("""
            WITH relation AS (
                SELECT r.oid, inventory.oid AS "Inventory"
                FROM pg_catalog.pg_class r
                JOIN pg_catalog.pg_class inventory ON inventory.oid = pg_catalog.to_regclass('"FoundationScheduleRoots"')
                    AND inventory.relnamespace = r.relnamespace
                WHERE r.oid = pg_catalog.to_regclass('"FoundationScheduleControls"') AND r.relkind = 'r'
            ), columns AS (
                SELECT array_agg(a.attname::text ORDER BY a.attnum) AS "Names",
                    bool_and(CASE WHEN a.attnum = 5 THEN a.attnotnull AND a.atttypid = 'pg_catalog.int8'::regtype
                        ELSE a.attnotnull = (a.attnum <> 8) AND a.atttypid = 'pg_catalog.text'::regtype
                            AND a.attcollation = pg_catalog.to_regcollation('pg_catalog."C"') END) AS "TypesValid"
                FROM relation JOIN pg_catalog.pg_attribute a ON a.attrelid = relation.oid
                WHERE a.attnum > 0 AND NOT a.attisdropped
            )
            SELECT EXISTS (SELECT 1 FROM relation, columns
                WHERE columns."TypesValid" AND columns."Names" = ARRAY['Tenant','Key','Definition','ActorType','Revision','Kind','Fingerprint','Reference']
                    AND (SELECT count(*) FROM pg_catalog.pg_constraint c WHERE c.conrelid = relation.oid AND c.convalidated AND (
                        (c.contype = 'p' AND c.conkey = ARRAY[1,2]::smallint[] AND NOT c.condeferrable)
                        OR (c.contype = 'f' AND c.conkey = ARRAY[8]::smallint[] AND c.confrelid = relation."Inventory"
                            AND c.confkey = ARRAY[4]::smallint[] AND c.condeferrable AND c.condeferred))) = 2
            ) AS "Value"
            """).SingleAsync(token);
        if (!valid) throw new StoreFormatException("The PostgreSQL schedule control definitions are incomplete.");
    }

    internal static void RequireIntent(StoredScheduleControl control, string operation, string kind, string? payload)
    {
        var intent = new ScheduleControlIntent(new(control.Definition, control.Key), control.Revision, control.Kind,
            control.Kind == ScheduleControlKind.Set ? payload : null);
        try
        {
            if (control.Tenant is not { Length: >= 1 and <= 64 } ||
                control.Tenant.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')))
                throw new ArgumentException("Invalid schedule control tenant.");
            RootScheduleInventory.RequireActorType(control.ActorType);
            intent.Validate();
        }
        catch (Exception error) when (error is ArgumentException or JsonException or NotSupportedException)
        {
            throw new StoreException(Failure.Definite, "Invalid trusted schedule control.", error);
        }
        if (operation != intent.Operation || kind != intent.MessageKind || payload != intent.Payload ||
            control.Fingerprint != intent.Fingerprint(control.Tenant, control.ActorType))
            throw new StoreException(Failure.Definite, "The trusted schedule control differs from its recorded intent.");
    }

    internal sealed record Watermark(bool SourceReady, string? Tenant, string? Key, string? Definition, string? ActorType,
        long? Revision, string? Kind, string? Fingerprint, string? Reference)
    {
        internal ScheduleControlResult? Classify(string tenant, string actorType, ScheduleControlIntent intent, string? reference)
        {
            if (!SourceReady) throw new StoreFormatException("The pinned schedule control store changed during admission.");
            if (Revision is null)
            {
                if (reference is not null) throw new StoreFormatException("The schedule root has no control watermark.");
                return null;
            }
            if (Tenant != tenant || Key != intent.Key.Key || Definition != intent.Key.Definition || ActorType != actorType ||
                Revision <= 0 || Kind is not ("set" or "stop") || Reference != reference ||
                Kind == "set" && Reference is null || Fingerprint is null || !FoundationRootCreator.IsGeneratedReference(Fingerprint))
                throw new StoreFormatException("The schedule control watermark differs from its scoped identity.");
            if (Revision > intent.Revision) return new(ScheduleControlOutcome.Stale, ActorReference);
            if (Revision < intent.Revision) return null;
            return new(Kind == intent.KindName && Fingerprint == intent.Fingerprint(tenant, actorType)
                ? ScheduleControlOutcome.Duplicate : ScheduleControlOutcome.Conflict, ActorReference);
        }

        private ActorRef? ActorReference => Reference is null ? null : new(Reference);
    }

    internal static Task<Watermark> ReadAsync(KernelDb db, string tenant, ScheduleRootKey key, CancellationToken token,
        Func<FormattableString, FormattableString>? bind = null) =>
        RootScheduleStatements.For(db).ReadControlAsync(db, tenant, key.Key, bind, token);

    internal static async Task WriteAsync(KernelDb db, string tenant, string actorType, ScheduleControlIntent intent, string? reference,
        Watermark prior, CancellationToken token, Func<FormattableString, FormattableString>? bind = null)
    {
        var fingerprint = intent.Fingerprint(tenant, actorType);
        var statements = RootScheduleStatements.For(db);
        var written = prior.Revision is null
            ? await statements.InsertControlAsync(db, tenant, actorType, intent, fingerprint, reference, bind, token)
            : await statements.AdvanceControlAsync(db, tenant, actorType, intent, fingerprint, reference, prior, bind, token);
        if (written != 1)
            throw new StoreFormatException("The schedule control watermark changed before its atomic write.");
    }
}
