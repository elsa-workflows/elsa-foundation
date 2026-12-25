using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The PostgreSQL retention operations: the table locks that order policy changes against owner commits, the actor
/// list quote and the PostgreSQL clock.
/// </summary>
internal sealed class PostgresRetentionStatements : RetentionStatements
{
    internal static readonly PostgresRetentionStatements Instance = new();

    private PostgresRetentionStatements() { }

    private sealed record PostgresPolicyRow(string? ActorType, long? Revision, long? FinishedTicks, long? CancelledTicks,
        long? FaultedTicks, byte[]? Authentication, byte[] Key, long AsOf);

    private sealed record PostgresRetentionQuote(long NewlyEligible, long AsOf, long ProviderNow,
        int? StoreSchema, int? MessageProtocol, int? JournalCodec);

    internal override async Task<ActorRetentionPolicy> ReadPolicyAsync(KernelDb db, string tenant, string type, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        var row = await ReadPolicyRowAsync(db, tenant, token);
        return DecodePolicy(tenant, type, row);
    }

    internal override async Task<ActorRetentionPolicyChange> ApplyPolicyAsync(KernelDb db, string tenant, string type,
        long expectedRevision, ActorRetentionWindows proposed, RetentionMillis after, long automaticLimit, string? confirmation,
        CancellationToken token)
    {
        await using var postgresTransaction = await db.Database.BeginTransactionAsync(token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        // Serialize policy CAS even while the tenant has no row. An unchanged policy never locks the actor projection.
        await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "elsa_engine_retention_policy" IN SHARE ROW EXCLUSIVE MODE""", token);
        var stored = await ReadPolicyRowAsync(db, tenant, token);
        var effective = DecodePolicy(tenant, type, stored);
        var result = await EvaluatePolicyChangeAsync(effective, expectedRevision, proposed, automaticLimit, stored.AsOf,
            new RetentionApproval(tenant, type, stored.Key), confirmation, async before =>
            {
                // Owner commits update this projection transactionally. Wait for existing writers and keep the latest
                // committed projection stable until the policy is applied or refused.
                await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "elsa_engine_actor_list" IN SHARE MODE""", token);
                return await ReadProjectedQuoteAsync(db, tenant, EncodeListFilter(type), null, before, after, null, token);
            });
        if (result.Outcome == ActorRetentionPolicyChangeOutcome.Applied)
        {
            var row = EncodeRetentionPolicy(tenant, type, result.Current, stored.Key);
            await WritePolicyAsync(db, tenant, expectedRevision, row, token);
            token.ThrowIfCancellationRequested();
            await postgresTransaction.CommitAsync(token);
        }
        return result;
    }

    internal override async Task<IDbContextTransaction> BeginSweepAsync(KernelDb db, CancellationToken token)
    {
        var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
            await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "elsa_engine_retention_policy" IN SHARE MODE""", token);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    internal override async Task<(RetentionMillis Windows, long AsOf)> ReadSweepPolicyAsync(KernelDb db, string tenant, string type,
        CancellationToken token)
    {
        var row = await ReadPolicyRowAsync(db, tenant, token);
        return (RetentionMillis.From(DecodePolicy(tenant, type, row).Windows), row.AsOf);
    }

    internal override string LockFreeRoots => "/* retention sweep */ FOR UPDATE SKIP LOCKED";

    internal override Task<ActorRetentionQuote> ReadQuoteAsync(KernelDb db, string tenant, string type, string? label,
        RetentionMillis before, RetentionMillis after, long? asOf, CancellationToken token) =>
        ReadProjectedQuoteAsync(db, tenant, EncodeListFilter(type), label is null ? null : EncodeListFilter(label), before, after,
            asOf, token);

    private static async Task<PostgresPolicyRow> ReadPolicyRowAsync(KernelDb db, string tenant, CancellationToken token) =>
        await db.Database.SqlQuery<PostgresPolicyRow>($"""
            SELECT policy."ActorType", policy."Revision", policy."FinishedTicks", policy."CancelledTicks", policy."FaultedTicks",
                policy."Authentication", issuer."Key", floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf"
            FROM "elsa_engine_reference_issuer" issuer LEFT JOIN "elsa_engine_retention_policy" policy ON policy."Tenant" = {tenant}
            """).SingleOrDefaultAsync(token) ?? throw new StoreFormatException(PostgresRootAdmission.RootIssuerMissing);

    private static ActorRetentionPolicy DecodePolicy(string tenant, string type, PostgresPolicyRow row) =>
        DecodeRetentionPolicy(tenant, type, row.Revision is { } revision
            ? new(row.ActorType!, revision, row.FinishedTicks, row.CancelledTicks, row.FaultedTicks, row.Authentication!)
            : null, row.Key);

    private static async Task WritePolicyAsync(KernelDb db, string tenant, long expected, RetentionPolicyRow row, CancellationToken token)
    {
        var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_retention_policy" AS current ("Tenant", "ActorType", "Revision", "FinishedTicks", "CancelledTicks",
                "FaultedTicks", "Authentication")
            SELECT {tenant}, {row.ActorType}, {row.Revision}, {row.FinishedTicks}, {row.CancelledTicks}, {row.FaultedTicks}, {row.Authentication}
            WHERE {expected} = 0 OR EXISTS (SELECT 1 FROM "elsa_engine_retention_policy" prior
                    WHERE prior."Tenant" = {tenant} AND prior."Revision" = {expected} AND prior."ActorType" = {row.ActorType})
            ON CONFLICT ("Tenant") DO UPDATE SET "Revision" = excluded."Revision", "FinishedTicks" = excluded."FinishedTicks",
                "CancelledTicks" = excluded."CancelledTicks", "FaultedTicks" = excluded."FaultedTicks", "Authentication" = excluded."Authentication"
            WHERE current."Revision" = {expected}
            """, token);
        if (affected != 1) throw new StoreFormatException("The retention policy changed during its activation.");
    }

    private static async Task<ActorRetentionQuote> ReadProjectedQuoteAsync(KernelDb db, string tenant, string type,
        string? label, RetentionMillis before, RetentionMillis after, long? asOf, CancellationToken token)
    {
        var expected = db.RequiredFormat;
        var row = await db.Database.SqlQuery<PostgresRetentionQuote>($"""
            WITH clock AS (SELECT floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "ProviderNow"),
            quote AS (SELECT "ProviderNow", coalesce({asOf}::bigint, "ProviderNow") AS "AsOf" FROM clock),
            windows("Status", "Previous", "Proposed") AS (VALUES
                ({(int)InstanceStatus.Finished}, {before.Finished}::bigint, {after.Finished}::bigint),
                ({(int)InstanceStatus.Cancelled}, {before.Cancelled}::bigint, {after.Cancelled}::bigint),
                ({(int)InstanceStatus.Faulted}, {before.Faulted}::bigint, {after.Faulted}::bigint))
            SELECT quote."AsOf", quote."ProviderNow",
                v."StoreSchema", v."MessageProtocol", v."JournalCodec",
                CASE WHEN quote."AsOf" <= quote."ProviderNow"
                    AND v."StoreSchema" = {expected.StoreSchema} AND v."MessageProtocol" = {expected.MessageProtocol}
                    AND v."JournalCodec" = {expected.JournalCodec}
                THEN (SELECT count(*) FROM "elsa_engine_actor_list" l JOIN windows w ON w."Status" = l."Status"
                    WHERE l."Tenant" = {tenant} AND l."Type" = {type}::jsonb
                        AND l."ParkAt" IS NULL AND l."TerminalRevision" > 0 AND l."EndedAt" > 0
                        AND l."EndedAt" <= quote."AsOf" - w."Proposed"
                        AND (w."Previous" IS NULL OR l."EndedAt" > quote."AsOf" - w."Previous")
                        AND ({label}::text IS NULL OR EXISTS (SELECT 1 FROM jsonb_array_elements(l."Labels") entry(value)
                            WHERE entry.value = {label}::jsonb)))
                ELSE 0 END AS "NewlyEligible"
            FROM quote LEFT JOIN "elsa_engine_store_version" v ON v."Id" = {StoreVersionEntity.MarkerId}
            """).SingleAsync(token);
        RequireSnapshotFormat(db, row.StoreSchema, row.MessageProtocol, row.JournalCodec);
        CheckQuoteClock(asOf, row.ProviderNow);
        return new(row.NewlyEligible, row.AsOf);
    }
}
