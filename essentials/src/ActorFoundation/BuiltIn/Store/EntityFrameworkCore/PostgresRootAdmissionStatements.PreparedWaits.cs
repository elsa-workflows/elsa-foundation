using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal static Task LockPreparedWaitReceiptTableAsync(KernelDb db, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE ONLY "FoundationPreparedWaitReceipts" IN ACCESS SHARE MODE
            """, token);

    internal static async Task CheckPreparedWaitAuthorityAsync(KernelDb db, CancellationToken token)
    {
        if (db.UsesMigrations) return;
        var format = db.RequiredFormat;
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM ONLY "KernelStoreVersions" version JOIN pg_catalog.pg_class marker ON marker.oid = version.tableoid
                JOIN pg_catalog.pg_class target ON target.oid = pg_catalog.to_regclass('"FoundationPreparedWaitReceipts"')
                    AND target.relnamespace = marker.relnamespace AND target.relkind = 'r' AND target.relpersistence = 'p'
                    AND NOT target.relrowsecurity AND NOT target.relforcerowsecurity
                    AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_inherits i WHERE target.oid IN (i.inhparent, i.inhrelid))
                WHERE version."Id" = {PreparedWaitAuthorityMarkerId} AND version."StoreSchema" = {format.StoreSchema}
                    AND version."MessageProtocol" = {format.MessageProtocol} AND version."JournalCodec" = {format.JournalCodec}) AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("The PostgreSQL prepared wait receipt relation does not belong to the installed root source.");
    }

    internal static Task DisableRowSecurityAsync(KernelDb db, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync("SET LOCAL row_security = off", token);

    internal static Task LockPreparedWaitTablesAsync(KernelDb db, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE ONLY "FoundationRootBirths", ONLY "Instances", ONLY "Subscriptions", ONLY "Messages" IN ACCESS SHARE MODE
            """, token);

    internal static FormattableString WithPreparedWaitSource(FormattableString query, PinnedRootSource pin) =>
        WithAdmissionSource(query, pin, "/*event-source*/", 5,
            """('"FoundationPreparedWaitReceipts"'), ('"Subscriptions"'), ('"FoundationRootBirths"'), ('"Instances"'), ('"Messages"')""",
            requirePermanentDirectRelations: true);

    internal override Task BypassRowSecurityAsync(KernelDb db, CancellationToken token) => DisableRowSecurityAsync(db, token);

    internal override Task LockPreparedWaitSourcesAsync(KernelDb db, CancellationToken token) => LockPreparedWaitTablesAsync(db, token);

    internal override Task LockPreparedWaitReceiptsAsync(KernelDb db, CancellationToken token) => LockPreparedWaitReceiptTableAsync(db, token);

    internal override Task CheckPreparedWaitReceiptsAsync(KernelDb db, CancellationToken token) => CheckPreparedWaitAuthorityAsync(db, token);

    internal override bool IsMissingRelation(Exception error) =>
        error is PostgresException { SqlState: PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.WrongObjectType };

    internal override FormattableString BindPreparedWaitSource(FormattableString query, RootSource pin) =>
        WithPreparedWaitSource(query, Pin(pin)!);
}
