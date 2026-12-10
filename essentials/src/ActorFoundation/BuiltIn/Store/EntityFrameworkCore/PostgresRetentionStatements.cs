using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The PostgreSQL retention operations: the pinned policy source in the marker schema, the table locks that order policy
/// changes against owner commits, the actor projection quote and the PostgreSQL clock.
/// </summary>
internal sealed class PostgresRetentionStatements : RetentionStatements
{
    internal static readonly PostgresRetentionStatements Instance = new();

    private PostgresRetentionStatements() { }

    private sealed record PostgresPolicyRow(string? ActorType, long? Revision, long? FinishedTicks, long? CancelledTicks,
        long? FaultedTicks, byte[]? Authentication, byte[] Key, long Relation, long AsOf);

    private sealed record PostgresRetentionQuote(long NewlyEligible, long AsOf, long ProviderNow, bool SourceReady,
        int? StoreSchema, int? MessageProtocol, int? JournalCodec, string? DefinitionStamp);

    internal override async Task<ActorRetentionPolicy> ReadPolicyAsync(KernelDb db, string tenant, string type, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var marker = await PostgresRootAdmissionStatements.PinRetentionPolicySourceAsync(db, token);
        var row = await ReadPolicyRowAsync(db, marker, tenant, token);
        return DecodePolicy(tenant, type, row);
    }

    internal override async Task<ActorRetentionPolicyChange> ApplyPolicyAsync(KernelDb db, string tenant, string type,
        long expectedRevision, ActorRetentionWindows proposed, RetentionMillis after, long automaticLimit, string? confirmation,
        CancellationToken token)
    {
        await using var postgresTransaction = await db.Database.BeginTransactionAsync(token);
        var marker = await PostgresRootAdmissionStatements.PinRetentionPolicySourceAsync(db, token);
        // Serialize policy CAS even while the tenant has no row. An unchanged policy never locks the actor projection.
        await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "FoundationRetentionPolicies" IN SHARE ROW EXCLUSIVE MODE""", token);
        var stored = await ReadPolicyRowAsync(db, marker, tenant, token);
        var effective = DecodePolicy(tenant, type, stored);
        var result = await EvaluatePolicyChangeAsync(effective, expectedRevision, proposed, automaticLimit, stored.AsOf,
            new RetentionApproval(tenant, type, stored.Key), confirmation, async before =>
            {
                // Owner commits update this projection transactionally. Wait for existing writers and keep the latest
                // committed projection stable until the policy is applied or refused.
                await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "FoundationActorList" IN SHARE MODE""", token);
                return await ReadProjectedQuoteAsync(db, tenant, EncodeListFilter(type), null, before, after, null, token, marker);
            });
        if (result.Outcome == ActorRetentionPolicyChangeOutcome.Applied)
        {
            var row = EncodeRetentionPolicy(tenant, type, result.Current, stored.Key);
            await WritePolicyAsync(db, marker, stored.Relation, tenant, expectedRevision, row, token);
            token.ThrowIfCancellationRequested();
            await postgresTransaction.CommitAsync(token);
        }
        return result;
    }

    internal override async Task<RetentionAdmissionPolicy> ReadAdmissionPolicyAsync(KernelDb db, string tenant, long? marker,
        long? now, CancellationToken token)
    {
        await LockPolicyAsync(db, marker, token);
        var stored = await ReadPolicyRowAsync(db, marker!.Value, tenant, token, "ShareLock");
        return new(DecodePolicy(tenant, stored.ActorType ?? "", stored), stored.ActorType, stored.AsOf);
    }

    internal override async Task<BatchPolicyReader> OpenBatchAsync(KernelDb db, uint? marker, CancellationToken token)
    {
        await LockPolicyAsync(db, marker, token);
        return async (tenant, type) =>
        {
            var row = await ReadPolicyRowAsync(db, marker!.Value, tenant, token, "ShareLock");
            return (RetentionMillis.From(DecodePolicy(tenant, type, row).Windows), row.AsOf);
        };
    }

    internal override Task<ActorRetentionQuote> ReadQuoteAsync(KernelDb db, string tenant, string type, string? label,
        RetentionMillis before, RetentionMillis after, long? asOf, CancellationToken token) =>
        ReadProjectedQuoteAsync(db, tenant, EncodeListFilter(type), label is null ? null : EncodeListFilter(label), before, after,
            asOf, token);

    private static Task<int> LockPolicyAsync(KernelDb db, long? marker, CancellationToken token)
    {
        if (marker is null) throw new StoreFormatException("Retention requires the pinned physical store.");
        return db.Database.ExecuteSqlRawAsync("""LOCK TABLE "FoundationRetentionPolicies" IN SHARE MODE""", token);
    }

    private static async Task<PostgresPolicyRow> ReadPolicyRowAsync(KernelDb db, long marker, string tenant,
        CancellationToken token, string? requiredLock = null)
    {
        try
        {
            return await db.Database.SqlQuery<PostgresPolicyRow>($"""
                SELECT r."ActorType", r."Revision", r."FinishedTicks", r."CancelledTicks", r."FaultedTicks",
                    r."Authentication", issuer."Key", policy.oid::bigint AS "Relation",
                    floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf"
                FROM pg_catalog.pg_class v
                JOIN pg_catalog.pg_class policy ON policy.oid = pg_catalog.to_regclass('"FoundationRetentionPolicies"')
                    AND policy.relnamespace = v.relnamespace AND policy.relkind = 'r'
                JOIN "FoundationRootIssuer" issuer ON issuer."Singleton" AND issuer."Partitions" > 0
                    AND length(issuer."Key") = 32
                JOIN pg_catalog.pg_class source ON source.oid = issuer.tableoid
                    AND source.relnamespace = v.relnamespace AND source.relkind = 'r'
                LEFT JOIN "FoundationRetentionPolicies" r ON r."Tenant" = {tenant} AND r.tableoid = policy.oid
                WHERE v.oid = pg_catalog.to_regclass('"KernelStoreVersions"') AND v.oid::bigint = {marker}
                    AND ({requiredLock}::text IS NULL OR EXISTS (SELECT 1 FROM pg_catalog.pg_locks l
                        WHERE l.pid = pg_catalog.pg_backend_pid() AND l.locktype = 'relation'
                            AND l.relation = policy.oid AND l.mode = {requiredLock} AND l.granted))
                """).SingleOrDefaultAsync(token)
                ?? throw new StoreFormatException("The PostgreSQL retention policy source is missing or changed.");
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            throw new StoreFormatException("The PostgreSQL retention policy source is unreadable.", error);
        }
    }

    private static ActorRetentionPolicy DecodePolicy(string tenant, string type, PostgresPolicyRow row) =>
        DecodeRetentionPolicy(tenant, type, row.Revision is { } revision
            ? new(row.ActorType!, revision, row.FinishedTicks, row.CancelledTicks, row.FaultedTicks, row.Authentication!)
            : null, row.Key);

    private static async Task WritePolicyAsync(KernelDb db, long marker, long policy, string tenant, long expected,
        RetentionPolicyRow row, CancellationToken token)
    {
        var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationRetentionPolicies" AS current ("Tenant", "ActorType", "Revision", "FinishedTicks", "CancelledTicks",
                "FaultedTicks", "Authentication")
            SELECT {tenant}, {row.ActorType}, {row.Revision}, {row.FinishedTicks}, {row.CancelledTicks}, {row.FaultedTicks}, {row.Authentication}
            WHERE EXISTS (SELECT 1 FROM pg_catalog.pg_class v
                JOIN pg_catalog.pg_class relation ON relation.oid = pg_catalog.to_regclass('"FoundationRetentionPolicies"')
                    AND relation.oid::bigint = {policy} AND relation.relnamespace = v.relnamespace
                WHERE v.oid = pg_catalog.to_regclass('"KernelStoreVersions"') AND v.oid::bigint = {marker})
                AND ({expected} = 0 OR EXISTS (SELECT 1 FROM "FoundationRetentionPolicies" prior
                    WHERE prior."Tenant" = {tenant} AND prior."Revision" = {expected} AND prior."ActorType" = {row.ActorType}))
            ON CONFLICT ("Tenant") DO UPDATE SET "Revision" = excluded."Revision", "FinishedTicks" = excluded."FinishedTicks",
                "CancelledTicks" = excluded."CancelledTicks", "FaultedTicks" = excluded."FaultedTicks", "Authentication" = excluded."Authentication"
            WHERE current."Revision" = {expected}
            """, token);
        if (affected != 1) throw new StoreFormatException("The PostgreSQL retention policy source changed during activation.");
    }

    private static async Task<ActorRetentionQuote> ReadProjectedQuoteAsync(KernelDb db, string tenant, string type,
        string? label, RetentionMillis before, RetentionMillis after, long? asOf, CancellationToken token, long? physicalMarker = null)
    {
        var expected = db.RequiredFormat;
        PostgresRetentionQuote row;
        try
        {
            row = await db.Database.SqlQuery<PostgresRetentionQuote>(PostgresRootActorStatements.ActorListQuery(db, ActorListProjection.Of(db), $"""
                WITH clock AS (SELECT floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "ProviderNow"),
                quote AS (SELECT "ProviderNow", coalesce({asOf}::bigint, "ProviderNow") AS "AsOf" FROM clock),
                readiness AS (SELECT /*actor-list-ready*/ AND
                    ({physicalMarker}::bigint IS NULL OR pg_catalog.to_regclass('"KernelStoreVersions"')::oid::bigint = {physicalMarker})
                    AS "SourceReady"),
                windows("Status", "Previous", "Proposed") AS (VALUES
                    ({(int)InstanceStatus.Finished}, {before.Finished}::bigint, {after.Finished}::bigint),
                    ({(int)InstanceStatus.Cancelled}, {before.Cancelled}::bigint, {after.Cancelled}::bigint),
                    ({(int)InstanceStatus.Faulted}, {before.Faulted}::bigint, {after.Faulted}::bigint))
                SELECT quote."AsOf", quote."ProviderNow", readiness."SourceReady",
                    v."StoreSchema", v."MessageProtocol", v."JournalCodec", /*definitions-stamp*/ AS "DefinitionStamp",
                    CASE WHEN readiness."SourceReady" AND quote."AsOf" <= quote."ProviderNow"
                        AND v."StoreSchema" = {expected.StoreSchema} AND v."MessageProtocol" = {expected.MessageProtocol}
                        AND v."JournalCodec" = {expected.JournalCodec}
                    THEN (SELECT count(*) FROM "FoundationActorList" l JOIN windows w ON w."Status" = l."Status"
                        WHERE l."Tenant" = {tenant} AND l."Type" = {type}::jsonb
                            AND l."ParkAt" IS NULL AND l."TerminalRevision" > 0 AND l."EndedAt" > 0
                            AND l."EndedAt" <= quote."AsOf" - w."Proposed"
                            AND (w."Previous" IS NULL OR l."EndedAt" > quote."AsOf" - w."Previous")
                            AND ({label}::text IS NULL OR EXISTS (SELECT 1 FROM jsonb_array_elements(l."Labels") entry(value)
                                WHERE entry.value = {label}::jsonb)))
                    ELSE 0 END AS "NewlyEligible"
                FROM quote CROSS JOIN readiness LEFT JOIN "KernelStoreVersions" v ON v."Id" = {StoreVersionEntity.MarkerId}
                """)).SingleAsync(token);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            throw new StoreFormatException("The root actor projection has an unreadable schema.", error);
        }
        catch (PostgresException error) when (error.SqlState.StartsWith("42", StringComparison.Ordinal) &&
            error.SqlState != PostgresErrorCodes.InsufficientPrivilege)
        {
            if (physicalMarker is not null)
                throw new StoreFormatException("The pinned retention projection has an unreadable schema.", error);
            await RequireStoreVersionsAsync(db, token);
            throw;
        }
        RequireSnapshotFormat(db, row.StoreSchema, row.MessageProtocol, row.JournalCodec, row.DefinitionStamp);
        RequireRootActorListSource(row.SourceReady);
        CheckQuoteClock(asOf, row.ProviderNow);
        return new(row.NewlyEligible, row.AsOf);
    }
}
