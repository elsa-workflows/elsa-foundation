using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

/// <summary>
/// Root admission on PostgreSQL. Every statement that writes or reads a receipt or birth also checks, in the same statement,
/// that the pinned marker and namespace still resolve: a schema rename can redirect unqualified names despite earlier table
/// locks. A statement whose source changed is refused as a format error.
/// </summary>
internal sealed partial class PostgresRootAdmissionStatements : RootAdmissionStatements
{
    internal static readonly PostgresRootAdmissionStatements Instance = new();

    private sealed record StartClaim(bool SourceReady, bool Claimed);
    private sealed record StartWrite(bool SourceReady, bool Claimed, bool Enqueued);
    private sealed record StartReceipt(bool SourceReady, string? Reference);
    private sealed record BirthFingerprint(bool SourceReady, string? Fingerprint);

    private const string ClaimReceiptSql = """
        INSERT INTO "FoundationRootReceipts" AS r ("Tenant","Operation","Reference","Until")
        SELECT {0}, {1}, {2}, floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {3}
        WHERE NOT {4} AND (SELECT "SourceReady" FROM source)
        ON CONFLICT ("Tenant","Operation") DO UPDATE SET "Reference" = EXCLUDED."Reference",
            "Until" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {3}
        WHERE r."Until" < floor(extract(epoch from clock_timestamp()) * 1000)::bigint
        """;

    private PostgresRootAdmissionStatements() { }

    internal override async Task<RootSource?> PinAsync(KernelDb db, bool loadIssuer, CancellationToken token, bool prove = false) =>
        await PinRootNamespaceAsync(db, loadIssuer, token, prove: prove);

    internal override async Task<RootIssuer> ReadIssuerAsync(KernelDb db, bool guarded, CancellationToken token)
    {
        if (!guarded)
            return await db.Database.SqlQueryRaw<RootIssuer>("""SELECT "Key", "Partitions" FROM "FoundationRootIssuer" """).SingleAsync(token);

        var issuer = await ReadGuardedAdmissionAsync(db, new("""SELECT issuer."Key", issuer."Partitions" """ + RootIssuerSource),
            ReadIssuer, token);
        return issuer ?? throw new StoreFormatException(RootIssuerMissing);
    }

    // All registrations and publications of a qualified key enter the same transaction order. The sorted lock IDs
    // also give a multi-wait checkpoint one acquisition order even if two keys share a hash.
    internal override Task LockKeysAsync(KernelDb db, string[] keys, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(ordered.lock_id)
            FROM (SELECT DISTINCT pg_catalog.hashtextextended(key COLLATE "C", 625728219) AS lock_id
                FROM unnest({keys}::text[]) AS waits(key)) ordered
            ORDER BY ordered.lock_id
            """, token);

    internal override Task<bool> IsBeforeDeadlineAsync(KernelDb db, long deadline, CancellationToken token) => db.Database.SqlQuery<bool>($"""
        SELECT ({deadline} > floor(extract(epoch from clock_timestamp()) * 1000)::bigint) AS "Value"
        """).SingleAsync(token);

    internal override async Task<bool> ClaimStartReceiptAsync(KernelDb db, RootSource? source, string tenant, string digest,
        string reference, long windowMs, CancellationToken token)
    {
        var claimSql = """
            WITH source AS MATERIALIZED (/*start-source*/), receipt AS (
            """ + ClaimReceiptSql + """

                RETURNING "Reference"
            )
            SELECT source."SourceReady", EXISTS (SELECT 1 FROM receipt) AS "Claimed" FROM source
            """;
        var claimQuery = FormattableStringFactory.Create(claimSql, tenant, digest, reference, windowMs, false);
        var claim = (await db.Database.SqlQuery<StartClaim>(WithStartSource(claimQuery, Pin(source))).ToListAsync(token)).Single();
        RequireStartSource(claim.SourceReady);
        return claim.Claimed;
    }

    // A live receipt wins even when the replay's encoded envelope is too large. When no receipt
    // wins, this transaction rolls back the claim if its creator cannot be stored.
    internal override async Task<RootStartWrite> WriteStartAsync(KernelDb db, RootSource? source, RootStartRow row, CancellationToken token)
    {
        var command = """
            WITH source AS MATERIALIZED (/*start-source*/), receipt AS (
            """ + ClaimReceiptSql + """

                RETURNING "Reference"
            ), accepted AS (
                SELECT "Reference" FROM receipt
                UNION ALL SELECT {2} WHERE {4} AND (SELECT "SourceReady" FROM source)
            ), birth AS (
                INSERT INTO "FoundationRootBirths" ("Tenant","Reference","Actor","Partition","Creation","Creator","Fingerprint","Executable")
                SELECT {0}, accepted."Reference", {5}, {6}, 1, {7}, {8}, {15}
                FROM accepted WHERE {9}
                RETURNING "Actor", "Partition", "Creator"
            ), creator AS (
                INSERT INTO "Messages" ("Id","InboxScope","Target","Partition","Kind","Due","Payload","Start","Done","Seen","Attempts","Trial","JobGeneration","ReplyTo")
                SELECT birth."Creator", 0, birth."Actor", birth."Partition", {10}, {11}, {12}, {13}, false, 0, 0, 0, 0, {14}
                FROM birth
                RETURNING "Id"
            )
            SELECT source."SourceReady", EXISTS (SELECT 1 FROM accepted) AS "Claimed",
                EXISTS (SELECT 1 FROM creator) AS "Enqueued"
            FROM source
            """;
        var creator = row.Creator;
        var writeQuery = FormattableStringFactory.Create(command, row.Tenant, row.Digest, row.Reference, row.WindowMs, row.ClaimFirst,
            creator.Target.Id, creator.Target.Partition, creator.InboxKey.Id, row.Fingerprint, row.Fits, creator.Kind, creator.Due ?? 0,
            (row.Fits ? row.Payload : null)!, row.Fits ? row.Header : "", row.ReplyAddress!, StartLabels.Executable(creator.Start)!);
        var write = (await db.Database.SqlQuery<StartWrite>(WithStartSource(writeQuery, Pin(source))).ToListAsync(token)).Single();
        RequireStartSource(write.SourceReady);
        return new(write.Claimed, write.Enqueued);
    }

    internal override async Task<string?> ReadStartReceiptAsync(KernelDb db, RootSource? source, string tenant, string digest,
        bool liveOnly, CancellationToken token)
    {
        var result = await db.Database.SqlQuery<StartReceipt>(WithStartSource($"""
            WITH source AS MATERIALIZED (/*start-source*/)
            SELECT source."SourceReady", (SELECT r."Reference" FROM "FoundationRootReceipts" r
                WHERE source."SourceReady" AND r."Tenant" = {tenant} AND r."Operation" = {digest}
                    AND (NOT {liveOnly} OR r."Until" >= floor(extract(epoch from clock_timestamp()) * 1000)::bigint))
                AS "Reference"
            FROM source
            """, Pin(source))).SingleAsync(token);
        RequireStartSource(result.SourceReady);
        return result.Reference;
    }

    internal override async Task<string?> ReadBirthFingerprintAsync(KernelDb db, RootSource? source, string tenant, string reference,
        CancellationToken token)
    {
        var result = await db.Database.SqlQuery<BirthFingerprint>(WithStartSource($"""
            WITH source AS MATERIALIZED (/*start-source*/)
            SELECT source."SourceReady", (SELECT b."Fingerprint" FROM "FoundationRootBirths" b
                WHERE source."SourceReady" AND b."Tenant" = {tenant} AND b."Reference" = {reference}) AS "Fingerprint"
            FROM source
            """, Pin(source))).SingleAsync(token);
        RequireStartSource(result.SourceReady);
        return result.Fingerprint;
    }

    private static PinnedRootSource? Pin(RootSource? source) => source switch
    {
        null => null,
        PinnedRootSource pin => pin,
        _ => throw new ArgumentException("The source was pinned by another engine.", nameof(source))
    };

    private static FormattableString WithStartSource(FormattableString query, PinnedRootSource? pin) =>
        WithAdmissionSource(query, pin, "/*start-source*/", 3, """('"FoundationRootReceipts"'), ('"FoundationRootBirths"'), ('"Messages"')""");

    private static void RequireStartSource(bool ready)
    {
        if (!ready) throw new StoreFormatException("The PostgreSQL root's pinned startup source changed before the write.");
    }
}
