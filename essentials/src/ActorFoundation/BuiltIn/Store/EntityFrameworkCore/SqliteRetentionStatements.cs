using Kernel.Foundation.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The SQLite retention operations: reads in one pinned WAL snapshot, the policy CAS in one immediate transaction, the root
/// issuer key and the SQLite clock.
/// </summary>
internal sealed class SqliteRetentionStatements : RetentionStatements
{
    internal static readonly SqliteRetentionStatements Instance = new();

    private SqliteRetentionStatements() { }

    internal override Task<ActorRetentionPolicy> ReadPolicyAsync(KernelDb db, string tenant, string type, CancellationToken token) =>
        ReadSqliteRootSnapshotAsync(db, async _ =>
        {
            var key = await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token);
            return await ReadPolicyAsync(db, tenant, type, key, token);
        }, token);

    internal override async Task<ActorRetentionPolicyChange> ApplyPolicyAsync(KernelDb db, string tenant, string type,
        long expectedRevision, ActorRetentionWindows proposed, RetentionMillis after, long automaticLimit, string? confirmation,
        CancellationToken token)
    {
        await db.Database.OpenConnectionAsync(token);
        token.ThrowIfCancellationRequested();
        await using var transaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: false);
        await using var enlistment = await db.Database.UseTransactionAsync(transaction, token);
        await RequireSqliteOperationalFormatAsync(db, token);
        var key = await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token);
        var current = await ReadPolicyAsync(db, tenant, type, key, token);
        var at = await ReadClockAsync(db, token);
        var change = await EvaluatePolicyChangeAsync(current, expectedRevision, proposed, automaticLimit, at,
            new RetentionApproval(tenant, type, key), confirmation, before => ReadQuoteAtAsync(db, tenant, type, null, before, after, at, token));
        if (change.Outcome == ActorRetentionPolicyChangeOutcome.Applied)
        {
            var row = EncodeRetentionPolicy(tenant, type, change.Current, key);
            await WritePolicyAsync(db, tenant, expectedRevision, row, token);
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
        }
        return change;
    }

    internal override async Task<RetentionAdmissionPolicy> ReadAdmissionPolicyAsync(KernelDb db, string tenant, long? marker,
        long? now, CancellationToken token)
    {
        var key = await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token);
        var row = await ReadPolicyRowAsync(db, tenant, token);
        return new(DecodeRetentionPolicy(tenant, row?.ActorType ?? "", row, key), row?.ActorType, now!.Value);
    }

    // SQLite already reserves the writer for the enclosing commit.
    internal override async Task<BatchPolicyReader> OpenBatchAsync(KernelDb db, uint? marker, CancellationToken token)
    {
        var key = await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token);
        var now = await ReadClockAsync(db, token);
        return async (tenant, type) =>
        {
            var saved = await ReadPolicyAsync(db, tenant, type, key, token);
            return (RetentionMillis.From(saved.Windows), now);
        };
    }

    internal override Task<ActorRetentionQuote> ReadQuoteAsync(KernelDb db, string tenant, string type, string? label,
        RetentionMillis before, RetentionMillis after, long? asOf, CancellationToken token) =>
        ReadSqliteRootSnapshotAsync(db,
            providerNow => ReadQuoteAtAsync(db, tenant, type, label, before, after, CheckQuoteClock(asOf, providerNow), token),
            token);

    private static Task<long> ReadClockAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<long>("SELECT " + SqliteCommitDialect.MillisecondClock + """ AS "Value" """).SingleAsync(token);

    private static async Task<ActorRetentionPolicy> ReadPolicyAsync(KernelDb db, string tenant, string type,
        byte[] key, CancellationToken token)
        => DecodeRetentionPolicy(tenant, type, await ReadPolicyRowAsync(db, tenant, token), key);

    private static Task<RetentionPolicyRow?> ReadPolicyRowAsync(KernelDb db, string tenant, CancellationToken token) =>
        db.Database.SqlQuery<RetentionPolicyRow>($"""
            SELECT "ActorType", "Revision", "FinishedTicks", "CancelledTicks", "FaultedTicks", "Authentication"
            FROM "FoundationRetentionPolicies" WHERE "Tenant" = {tenant}
            """).SingleOrDefaultAsync(token);

    private static async Task WritePolicyAsync(KernelDb db, string tenant, long expected, RetentionPolicyRow row,
        CancellationToken token)
    {
        var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationRetentionPolicies" ("Tenant", "ActorType", "Revision", "FinishedTicks", "CancelledTicks",
                "FaultedTicks", "Authentication")
            SELECT {tenant}, {row.ActorType}, {row.Revision}, {row.FinishedTicks}, {row.CancelledTicks}, {row.FaultedTicks}, {row.Authentication}
            WHERE {expected} = 0 OR EXISTS (SELECT 1 FROM "FoundationRetentionPolicies" prior
                WHERE prior."Tenant" = {tenant} AND prior."Revision" = {expected} AND prior."ActorType" = {row.ActorType})
            ON CONFLICT ("Tenant") DO UPDATE SET "Revision" = excluded."Revision", "FinishedTicks" = excluded."FinishedTicks",
                "CancelledTicks" = excluded."CancelledTicks", "FaultedTicks" = excluded."FaultedTicks", "Authentication" = excluded."Authentication"
            WHERE "FoundationRetentionPolicies"."Revision" = {expected}
            """, token);
        if (affected != 1) throw new StoreFormatException("The SQLite retention policy changed during activation.");
    }

    private static async Task<ActorRetentionQuote> ReadQuoteAtAsync(KernelDb db, string tenant, string type,
        string? label, RetentionMillis before, RetentionMillis after, long at, CancellationToken token)
    {
        var count = await db.Database.SqlQuery<long>($"""
            WITH windows("Status", "Previous", "Proposed") AS (VALUES
                ({(int)InstanceStatus.Finished}, {before.Finished}, {after.Finished}),
                ({(int)InstanceStatus.Cancelled}, {before.Cancelled}, {after.Cancelled}),
                ({(int)InstanceStatus.Faulted}, {before.Faulted}, {after.Faulted}))
            SELECT count(*) AS "Value"
            FROM "FoundationActorList" l JOIN windows w ON w."Status" = l."Status"
            WHERE l."Tenant" = {tenant} AND l."Type" COLLATE BINARY = {type}
                AND l."ParkAt" IS NULL AND l."TerminalRevision" > 0 AND l."EndedAt" > 0
                AND l."EndedAt" <= {at} - w."Proposed"
                AND (w."Previous" IS NULL OR l."EndedAt" > {at} - w."Previous")
                AND ({label} IS NULL OR EXISTS (SELECT 1 FROM json_each(l."Labels") entry WHERE entry.value COLLATE BINARY = {label}))
            """).SingleAsync(token);
        return new ActorRetentionQuote(count, at);
    }
}
