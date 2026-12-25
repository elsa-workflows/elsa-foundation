using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal override async Task<byte[]> ReadIssuerKeyAsync(KernelDb db, CancellationToken token) =>
        await db.Database.SqlQueryRaw<byte[]>("""SELECT "Key" AS "Value" FROM "elsa_engine_reference_issuer" """).SingleOrDefaultAsync(token)
        ?? throw new StoreFormatException(PostgresRootAdmission.RootIssuerMissing);

    internal override Task<int> ReadInstalledPartitionsAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQuery<int>($"""
            SELECT issuer."PartitionCount" AS "Value" FROM "elsa_engine_reference_issuer" issuer CROSS JOIN "elsa_engine_partition" p
            GROUP BY issuer."PartitionCount"
            HAVING issuer."PartitionCount" = count(p."Id") AND min(p."Id") = 0 AND max(p."Id") = issuer."PartitionCount" - 1
            """).SingleOrDefaultAsync(token);

    internal override Task<CreationAddress?> ReadFirstCreationAsync(KernelDb db, string tenant, string reference,
        CancellationToken token) => db.Database.SqlQuery<CreationAddress>($"""
            SELECT "Actor" AS "Id", "Creation" FROM "elsa_engine_root" WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Creation" = 1
            """).SingleOrDefaultAsync(token);

    internal override Task<MessageEntity?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference,
        CancellationToken token) => db.Messages.FromSqlInterpolated($"""
            SELECT m.* FROM "elsa_engine_message" m JOIN "elsa_engine_root" b
            ON b."Creator" = m."Id" AND m."InboxScope" = 0 AND b."Actor" = m."Target"
            WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND NOT m."Done"
            """).AsNoTracking().SingleOrDefaultAsync(token);
}
