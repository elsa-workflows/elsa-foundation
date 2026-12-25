using Kernel.Foundation.Hosting;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

/// <summary>
/// Root admission on PostgreSQL.
/// </summary>
internal sealed partial class PostgresRootAdmissionStatements : RootAdmissionStatements
{
    internal static readonly PostgresRootAdmissionStatements Instance = new();

    private const string ClaimReceiptSql = """
        INSERT INTO "elsa_engine_start_receipt" AS r ("Tenant","Operation","Reference","Until")
        SELECT {0}, {1}, {2}, floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {3}
        ON CONFLICT ("Tenant","Operation") DO UPDATE SET "Reference" = EXCLUDED."Reference",
            "Until" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {3}
        WHERE r."Until" < floor(extract(epoch from clock_timestamp()) * 1000)::bigint
        """;

    private PostgresRootAdmissionStatements() { }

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

    internal override async Task<RootStartWrite> WriteStartAsync(KernelDb db, RootStartRow row, CancellationToken token)
    {
        var command = """
            WITH receipt AS (
            """ + ClaimReceiptSql + """

                RETURNING "Reference"
            ), birth AS (
                INSERT INTO "elsa_engine_root" ("Tenant","Reference","Actor","Partition","Creation","Creator","Fingerprint","Executable")
                SELECT {0}, receipt."Reference", {4}, {5}, 1, {6}, {7}, {13}
                FROM receipt
                RETURNING "Actor", "Partition", "Creator"
            ), creator AS (
                INSERT INTO "elsa_engine_message" ("Id","InboxScope","Target","Partition","Kind","Due","Payload","Start","Done","Seen","Attempts","Trial","JobGeneration","ReplyTo")
                SELECT birth."Creator", 0, birth."Actor", birth."Partition", {8}, {9}, {10}, {11}, false, 0, 0, 0, 0, {12}
                FROM birth
                RETURNING "Id"
            )
            SELECT EXISTS (SELECT 1 FROM receipt) AS "Claimed",
                EXISTS (SELECT 1 FROM creator) AS "Enqueued"
            """;
        var creator = row.Creator;
        var writeQuery = FormattableStringFactory.Create(command, row.Tenant, row.Digest, row.Reference, row.WindowMs,
            creator.Target.Id, creator.Target.Partition, creator.InboxKey.Id, row.Fingerprint, creator.Kind, creator.Due ?? 0,
            row.Payload!, row.Header, row.ReplyAddress!, StartLabels.Executable(creator.Start)!);
        return (await db.Database.SqlQuery<RootStartWrite>(writeQuery).ToListAsync(token)).Single();
    }

    internal override Task<string?> ReadStartReceiptAsync(KernelDb db, string tenant, string digest, bool liveOnly,
        CancellationToken token) =>
        db.Database.SqlQuery<string>($"""
            SELECT "Reference" AS "Value" FROM "elsa_engine_start_receipt" WHERE "Tenant" = {tenant} AND "Operation" = {digest}
                AND (NOT {liveOnly} OR "Until" >= floor(extract(epoch from clock_timestamp()) * 1000)::bigint)
            """).SingleOrDefaultAsync(token);

    internal override Task<string?> ReadBirthFingerprintAsync(KernelDb db, string tenant, string reference, CancellationToken token) =>
        db.Database.SqlQuery<string>($"""
            SELECT "Fingerprint" AS "Value" FROM "elsa_engine_root" WHERE "Tenant" = {tenant} AND "Reference" = {reference}
            """).SingleOrDefaultAsync(token);
}
