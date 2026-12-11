using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmission;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal static async Task<(ScheduleWrite Write, string Reference)> InsertScheduleCreatorAsync(KernelDb db, string tenant,
        ScheduleRootKey key, string actorType, StartSpec specification, PinnedRootSource pin,
        Func<FormattableString, FormattableString> bind, CancellationToken cancellationToken)
    {
        var issuer = pin.Issuer ?? throw new StoreFormatException("The pinned root store has no issuer.");
        var creator = RootScheduleInventory.BuildCreator(key, tenant, specification, issuer.Key, issuer.Partitions, out var reference);
        var (header, payload) = EncodeCreator(creator);
        if (!FitsEnvelope(header, payload)) throw new MetadataLimitExceeded(nameof(specification), EfStore.RootContentBytes);
        var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
        var result = (await db.Database.SqlQuery<ScheduleWrite>(bind($"""
            WITH source AS MATERIALIZED (/*schedule-source*/), claimed AS (
                INSERT INTO "FoundationScheduleRoots" ("Tenant", "Key", "Definition", "Reference", "ActorType")
                SELECT {tenant}, {key.Key}, {key.Definition}, {reference}, {actorType} FROM source WHERE "SourceReady"
                ON CONFLICT ("Tenant", "Key") DO NOTHING RETURNING "Reference"
            ), birth AS (
                INSERT INTO "FoundationRootBirths" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
                SELECT {tenant}, "Reference", {creator.Target.Id}, {creator.Target.Partition}, 1, {creator.InboxKey.Id}, {fingerprint}
                FROM claimed
                RETURNING "Actor", "Partition", "Creator"
            ), creator AS (
                INSERT INTO "Messages" ("Id", "InboxScope", "Target", "Partition", "Kind", "Due", "Payload", "Start",
                    "Done", "Seen", "Attempts", "Trial", "JobGeneration")
                SELECT birth."Creator", 0, birth."Actor", birth."Partition", {creator.Kind}, 0, {payload}::text, {header},
                    false, 0, 0, 0, 0 FROM birth
                RETURNING "Id"
            )
            SELECT source."SourceReady", EXISTS (SELECT 1 FROM claimed) AS "Claimed",
                EXISTS (SELECT 1 FROM creator) AS "Enqueued" FROM source
            """)).ToListAsync(cancellationToken)).Single();
        return (result, reference);
    }

    internal static async Task<PinnedRootSource> PinScheduleStoreAsync(KernelDb db, bool writing, CancellationToken token, bool loadIssuer = false)
    {
        var pin = await PinRootNamespaceAsync(db, loadIssuer: writing || loadIssuer, token)
            ?? throw new StoreFormatException("PostgreSQL schedule inventory requires a pinned root store.");
        try
        {
            await db.Database.ExecuteSqlRawAsync(writing
                ? """LOCK TABLE "FoundationScheduleRoots" IN ROW EXCLUSIVE MODE"""
                : """LOCK TABLE "FoundationScheduleRoots" IN ACCESS SHARE MODE""", token);
        }
        catch (Npgsql.PostgresException error) when (IsUnavailableSelectedSchema(error))
        {
            throw new StoreFormatException("The qualified schedule inventory is unreadable.", error);
        }
        await RootScheduleInventory.RequirePostgresDefinitionsAsync(db, token);
        return pin;
    }

    internal static async Task LockScheduleOwnerModeAsync(KernelDb db, CancellationToken token)
    {
        try { await db.Database.ExecuteSqlRawAsync("""LOCK TABLE ONLY "FoundationScheduleOwnerMode" IN ACCESS SHARE MODE""", token); }
        catch (Npgsql.PostgresException error) when (IsUnavailableSelectedSchema(error))
        {
            throw new StoreFormatException("The schedule owner mode is unreadable.", error);
        }
    }

    internal static FormattableString BindScheduleOwnerSource(FormattableString sql, PinnedRootSource pin) =>
        WithAdmissionSource(sql, pin, "/*schedule-source*/", 1, """('"FoundationScheduleOwnerMode"')""",
            requirePermanentDirectRelations: true);

    internal static FormattableString BindScheduleSource(FormattableString sql, PinnedRootSource pin) =>
        WithAdmissionSource(sql, pin, "/*schedule-source*/", 3,
            """('"FoundationScheduleRoots"'), ('"FoundationRootBirths"'), ('"Messages"')""");

    internal override async Task<RootSource> PinScheduleSourceAsync(KernelDb db, bool writing, CancellationToken token,
        bool loadIssuer = false) => await PinScheduleStoreAsync(db, writing, token, loadIssuer);

    internal override Task<(ScheduleWrite Write, string Reference)> WriteScheduleCreatorAsync(KernelDb db, string tenant,
        ScheduleRootKey key, string actorType, StartSpec specification, RootSource pin, Func<FormattableString, FormattableString> bind,
        CancellationToken token) => InsertScheduleCreatorAsync(db, tenant, key, actorType, specification, Pin(pin)!, bind, token);

    internal override Task LockOwnerModeSourcesAsync(KernelDb db, CancellationToken token) => LockScheduleOwnerModeAsync(db, token);

    internal override FormattableString BindOwnerModeSource(FormattableString sql, RootSource pin) => BindScheduleOwnerSource(sql, Pin(pin)!);

    internal override FormattableString BindScheduleRootSource(FormattableString sql, RootSource pin) => BindScheduleSource(sql, Pin(pin)!);
}
