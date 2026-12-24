using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal const string RootIssuerSource = """
        FROM ONLY "FoundationRootIssuer" issuer
        JOIN pg_catalog.pg_class i ON i.oid = issuer.tableoid AND i.relkind = 'r'
        JOIN pg_catalog.pg_class source ON source.oid = pg_catalog.to_regclass('"Instances"')
            AND source.relnamespace = i.relnamespace AND source.relkind = 'r'
        JOIN pg_catalog.pg_class marker ON marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"')
            AND marker.relnamespace = i.relnamespace AND marker.relkind = 'r'
        """;

    // Reads pin the issuer to the schema of the marker and the actor list, which every generated-root install
    // creates. Journal and inbox tails do not read the list, so a store installed before it existed is refused here
    // until the installer runs again. A checkpoint relation that resolves must share that schema, but a
    // renamed source is allowed: projections such as workflow history keep serving without it. A schema earlier
    // on the search path that holds all three relations is treated as the store; that is out of scope here.
    private const string RootReadIssuerSource = """
        FROM "FoundationRootIssuer" issuer
        JOIN pg_catalog.pg_class i ON i.oid = issuer.tableoid AND i.relkind = 'r'
        JOIN pg_catalog.pg_class marker ON marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"')
            AND marker.relnamespace = i.relnamespace AND marker.relkind = 'r'
        JOIN pg_catalog.pg_class list ON list.oid = pg_catalog.to_regclass('"FoundationActorList"')
            AND list.relnamespace = i.relnamespace AND list.relkind = 'r'
        WHERE NOT EXISTS (SELECT 1 FROM pg_catalog.pg_class source
            WHERE source.oid = pg_catalog.to_regclass('"Instances"')
                AND (source.relnamespace <> i.relnamespace OR source.relkind <> 'r'))
        """;

    private const string ReadIssuerMissing = "The root read issuer must share one schema with the store marker and actor list, " +
        "and an \"Instances\" relation that resolves must be a table in it.";

    internal override async Task<byte[]> ReadIssuerKeyAsync(KernelDb db, bool readSource, CancellationToken token) =>
        await db.Database.SqlQueryRaw<byte[]>("""SELECT issuer."Key" AS "Value" """ + (readSource ? RootReadIssuerSource : RootIssuerSource))
            .SingleOrDefaultAsync(token)
        ?? throw new StoreFormatException(readSource ? ReadIssuerMissing : RootIssuerMissing);

    internal override Task<int> ReadInstalledPartitionsAsync(KernelDb db, CancellationToken token)
    {
        var sql = $"""
            SELECT issuer."Partitions" AS "Value" {RootIssuerSource}
            JOIN pg_catalog.pg_class placement ON placement.oid = pg_catalog.to_regclass('"Partitions"')
                AND placement.relnamespace = i.relnamespace AND placement.relkind = 'r'
            CROSS JOIN "Partitions" p
            GROUP BY issuer."Partitions"
            HAVING issuer."Partitions" = count(p."Id") AND min(p."Id") = 0 AND max(p."Id") = issuer."Partitions" - 1
            """;
        return db.Database.SqlQueryRaw<int>(sql).SingleOrDefaultAsync(token);
    }

    internal override Task<CreationAddress?> ReadFirstCreationAsync(KernelDb db, string tenant, string reference,
        CancellationToken token) => db.Database.SqlQuery<CreationAddress>($"""
            SELECT "Actor" AS "Id", "Creation" FROM "FoundationRootBirths" WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Creation" = 1
            """).SingleOrDefaultAsync(token);

    internal override Task<int> SweepReceiptsAsync(KernelDb db, CancellationToken token) => db.Database.ExecuteSqlRawAsync("""
            DELETE FROM "FoundationRootReceipts" WHERE "Until" < floor(extract(epoch from clock_timestamp()) * 1000)::bigint
            """, token);

    internal override Task<MessageEntity?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference,
        CancellationToken token) => db.Messages.FromSqlInterpolated($"""
            SELECT m.* FROM "Messages" m JOIN "FoundationRootBirths" b
            ON b."Creator" = m."Id" AND m."InboxScope" = 0 AND b."Actor" = m."Target"
            WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND NOT m."Done"
            """).AsNoTracking().SingleOrDefaultAsync(token);
}
