using System.Data;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.PostgresRootAdmissionStatements;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal const int PreparedWaitAuthorityMarkerId = 6;

    private sealed record PreparedWaitInstallState(bool HasTable, bool HasRoot, bool HasMarker);

    internal static async Task<bool> MayCreatePreparedWaitAuthorityAsync(KernelDb db, CancellationToken token)
    {
        var state = await db.Database.SqlQuery<PreparedWaitInstallState>($"""
            SELECT pg_catalog.to_regclass('"FoundationPreparedWaitReceipts"') IS NOT NULL AS "HasTable",
                pg_catalog.to_regclass('"FoundationRootIssuer"') IS NOT NULL AS "HasRoot",
                EXISTS (SELECT 1 FROM ONLY "KernelStoreVersions" WHERE "Id" = {PreparedWaitAuthorityMarkerId}) AS "HasMarker"
            """).SingleAsync(token);
        if (!state.HasTable && !state.HasRoot && !state.HasMarker) return true;
        if (state is { HasTable: true, HasRoot: true, HasMarker: true }) return false;
        throw new StoreFormatException("The PostgreSQL prepared wait authority is incomplete.");
    }

    internal static async Task InstallPreparedWaitAuthorityAsync(KernelDb db, bool createAuthority, CancellationToken token)
    {
        var format = db.RequiredFormat;
        var table = RootEventAdmission.PreparedWaitReceiptTable;
        if (createAuthority)
        {
            await db.Database.ExecuteSqlRawAsync(Definition(table), token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "KernelStoreVersions" ("Id", "StoreSchema", "MessageProtocol", "JournalCodec")
                VALUES ({PreparedWaitAuthorityMarkerId}, {format.StoreSchema}, {format.MessageProtocol}, {format.JournalCodec})
                """, token);
        }
        await VerifyPreparedWaitDefinitionsAsync(db, token);
    }

    private static string Definition(string name) => $"""CREATE TABLE "{name}" ({RootEventAdmission.PreparedWaitReceiptColumns(sqlite: false)})""";

    private static async Task VerifyPreparedWaitDefinitionsAsync(KernelDb db, CancellationToken token)
    {
        await RequirePreparedWaitAuthorityAsync(db, PostgresRootAdmissionStatements.Instance, token);
        await EfStore.RequirePostgresTableDefinitionsAsync(db, RootEventAdmission.PreparedWaitReceiptTable, Definition, token);
    }

    private static async Task RequirePreparedWaitAuthorityAsync(KernelDb db, RootAdmissionStatements statements, CancellationToken token)
    {
        try
        {
            await statements.LockPreparedWaitReceiptsAsync(db, token);
        }
        catch (Exception error) when (statements.IsMissingRelation(error))
        {
            throw new StoreFormatException("The PostgreSQL prepared wait receipt relation is missing.", error);
        }
        await statements.CheckPreparedWaitReceiptsAsync(db, token);
    }

    internal async Task<PreparedWaitReceipt> DeliverPreparedWaitsAsync(Contract.BoundScope scope, string operation, string sourceDigest,
        IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew, CancellationToken token)
    {
        if (scope.IsHostIsolated) throw new ArgumentException("A prepared external wait source requires an ordinary tenant.", nameof(scope));
        var selected = RootEventAdmission.SnapshotPreparedWaitDeliveries(operation, sourceDigest, deliveries);
        for (var retry = 0; ; retry++)
        {
            try { return await DeliverAsync(); }
            catch (PostgresException error) when (retry < 2 &&
                error.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10 * (retry + 1)), token);
            }
        }

        async Task<PreparedWaitReceipt> DeliverAsync()
        {
            using var attempt = pressure?.Begin(scope.Tenant, RootAdmissionKind.Input);
            await using var db = create();
            if (!db.UsesPreparedWaitDelivery) throw new NotSupportedException("The selected store cannot admit a prepared wait source.");
            RequirePressureProfile(db);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            await RootAdmissionStatements.For(db).BypassRowSecurityAsync(db, token);
            var pin = await RootAdmissionStatements.For(db).PinAsync(db, loadIssuer: false, token) ??
                throw new StoreFormatException("Prepared wait admission requires a pinned PostgreSQL source.");
            await RootAdmissionStatements.For(db).LockPreparedWaitSourcesAsync(db, token);
            await RequirePreparedWaitAuthorityAsync(db, RootAdmissionStatements.For(db), token);
            var operationLock = scope.Tenant + "\u001fprepared-waits:" + operation;
            await RootAdmissionStatements.For(db).LockKeysAsync(db,
                [operationLock, .. selected.Select(delivery => scope.Tenant + "_" + delivery.Key)], token);
            var now = await RootAdmissionStatements.For(db).ReadClockAsync(db, token);
            var receipt = await RootEventAdmission.DeliverPreparedWaitsAsync(db, scope.Tenant, operation, sourceDigest,
                selected, allowNew, now, deduplicationWindow, attempt, Bind, token);
            await CommitAsync(db, transaction, token);
            attempt?.Committed();
            return receipt;

            FormattableString Bind(FormattableString query) => RootAdmissionStatements.For(db).BindPreparedWaitSource(query, pin);
        }
    }
}
