using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal override Task<long> ReadClockAsync(KernelDb db, CancellationToken token) => db.Database.SqlQueryRaw<long>("""
        SELECT floor(extract(epoch from clock_timestamp()) * 1000)::bigint AS "Value"
        """).SingleAsync(token);

    internal override Task<CreationAddress?> ReadRootAddressAsync(KernelDb db, string tenant, string reference, bool guarded,
        CancellationToken token)
    {
        if (!guarded)
            return db.Database.SqlQuery<CreationAddress>($"""
                SELECT "Actor" AS "Id", "Creation" FROM "FoundationRootBirths"
                WHERE "Tenant" = {tenant} AND "Reference" = {reference}
                """).SingleOrDefaultAsync(token);

        var lookup = new NpgsqlBatchCommand("""
            SELECT "Actor", "Creation" FROM "FoundationRootBirths" WHERE "Tenant" = $1 AND "Reference" = $2
            """);
        lookup.Parameters.Add(new NpgsqlParameter<string> { TypedValue = tenant });
        lookup.Parameters.Add(new NpgsqlParameter<string> { TypedValue = reference });
        return ReadGuardedAdmissionAsync(db, lookup, static reader => new CreationAddress(reader.GetString(0), reader.GetInt64(1)), token);
    }

    internal override Task<InstanceStatus?> LockRootStatusAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        CancellationToken token) =>
        db.Database.SqlQuery<InstanceStatus?>($"""
            SELECT "Status" AS "Value" FROM "Instances"
            WHERE "Id" = {address.Id} AND "FoundationTenant" = {tenant} AND "FoundationReference" = {reference} AND NOT "Retired"
            FOR SHARE
            """).SingleOrDefaultAsync(token);

    internal override async Task<bool> LockPendingCreatorAsync(KernelDb db, string reference, CancellationToken token)
    {
        var pending = await db.Database.SqlQuery<string>($"""
            SELECT m."Id" AS "Value" FROM "Messages" m
            JOIN "FoundationRootBirths" b ON b."Creator" = m."Id" AND b."Actor" = m."Target"
            WHERE b."Reference" = {reference} AND m."InboxScope" = 0 AND NOT m."Done"
                AND NOT EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = b."Actor")
            FOR SHARE OF m
            """).ToListAsync(token);
        return pending.Count != 0;
    }

    internal override Task<bool> IsParkedAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "Instances" WHERE "Id" = {address.Id} AND "Partition" = {new InstanceRef(address.Id).Partition}
                AND "FoundationTenant" = {tenant} AND "FoundationReference" = {reference} AND NOT "Retired"
                AND "FoundationParkAt" IS NOT NULL) AS "Value"
            """).SingleAsync(token);

    // The admission's status read already holds a share lock on this exact checkpoint until the receipt lookup ends.
    internal override Task<bool> IsQualifiedTerminalAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        InstanceStatus status, string stateFamily, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "Instances"
                WHERE "Id" = {address.Id} AND "Partition" = {new InstanceRef(address.Id).Partition}
                    AND "FoundationTenant" = {tenant} AND "FoundationReference" = {reference} AND NOT "Retired"
                    AND "Status" = {(int)status} AND starts_with("State", {stateFamily})
                    AND "FoundationTerminalAt" IS NOT NULL AND "FoundationTerminalRevision" = "Revision") AS "Value"
            """).SingleAsync(token);

    internal override Task<bool> HasDirectReceiptAsync(KernelDb db, string reference, string digest, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "FoundationDirectReceipts"
                WHERE "Reference" = {reference} AND "Operation" = {digest}
                    AND "Until" >= floor(extract(epoch from clock_timestamp()) * 1000)::bigint) AS "Value"
            """).SingleAsync(token);

    internal override async Task<long?> ClaimDirectReceiptAsync(KernelDb db, string reference, string digest, long windowMs,
        CancellationToken token)
    {
        var receipt = await db.Database.SqlQuery<long>($"""
            INSERT INTO "FoundationDirectReceipts" AS r ("Reference", "Operation", "Until")
            VALUES ({reference}, {digest}, floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {windowMs})
            ON CONFLICT ("Reference", "Operation") DO UPDATE
                SET "Until" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {windowMs}
            WHERE r."Until" < floor(extract(epoch from clock_timestamp()) * 1000)::bigint
            RETURNING "Until" AS "Value"
            """).ToListAsync(token);
        return receipt.Count == 0 ? null : receipt.Single();
    }

    internal override Task<List<MessageEntity>> ReadPendingDirectAsync(KernelDb db, string tenant, string reference,
        CancellationToken token) =>
        db.Messages.FromSqlInterpolated($"""
            SELECT m.* FROM "Messages" m JOIN "FoundationRootBirths" b
                ON b."Actor" = m."Target" AND b."Partition" = m."Partition" AND b."Creation" = 1
            WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND m."InboxScope" = {InboxKey.FoundationOccurrenceScope}
                AND m."EventMatch" IS NULL AND NOT m."Done" AND m."Id" NOT LIKE 'operator/%' ORDER BY m."Seq"
            """).AsNoTracking().ToListAsync(token);

    internal override Task<int> SweepDirectReceiptsAsync(KernelDb db, CancellationToken token) => db.Database.ExecuteSqlRawAsync("""
        DELETE FROM "FoundationDirectReceipts" WHERE "Until" < floor(extract(epoch from clock_timestamp()) * 1000)::bigint
        """, token);

    internal override async Task LockCallerKeyAsync(KernelDb db, string key, CancellationToken token)
    {
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE "FoundationKeyBindings", "FoundationKeyReceipts", "FoundationRootChildCascades" IN ACCESS SHARE MODE
            """, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({key}, 48602345))
            """, token);
    }
}
