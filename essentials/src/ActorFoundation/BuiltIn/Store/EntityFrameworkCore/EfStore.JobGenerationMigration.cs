using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    /// <summary>Run during the coordinated stop. Preserves the ordinary, immediate-continuation, or timer profile.
    /// Existing checkpoints and messages retain null/zero generation.</summary>
    public async Task<bool> UpgradeJobGenerationFormatAsync(CancellationToken cancellationToken = default)
    {
        // Select the migration from the persisted protocol. AdvanceStoreFormatAsync rechecks its
        // exact source and target under the marker lock before any DDL or marker publication.
        await using var db = create();
        var stored = await ReadStoreFormatAsync(db, FormatLock.None, cancellationToken);
        var continuation = db.Database.IsNpgsql() && stored.MessageProtocol is 3 or 4;
        var expected = new StoreFormat(2, continuation ? stored.MessageProtocol : 1, 1);
        var next = new StoreFormat(3, continuation ? stored.MessageProtocol : 2, 1);
        var advanced = await AdvanceStoreFormatAsync(expected, next, async (transaction, token) =>
        {
            await LockRootSchemaAsync(transaction, token);
            await AddGenerationColumns(transaction, token);
            if (continuation) await InstallRootSelfAsync(transaction, token);
            await BackfillRootActorListAsync(transaction, token);
        }, cancellationToken);
        if (!advanced && db.Database.IsNpgsql())
        {
            // An earlier coordinator can have advanced the format before this projection was required.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var current = await ReadStoreFormatAsync(db, FormatLock.Shared, cancellationToken);
            if (current != next)
                throw new StoreFormatException($"Cannot prepare the root actor projection for {next}. The store records {current}.");
            await LockRootSchemaAsync(db, cancellationToken);
            await BackfillRootActorListAsync(db, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        return advanced;
    }

    // Root admission takes this lock after the format marker and before any root-table DDL.
    private static Task LockRootSchemaAsync(KernelDb db, CancellationToken token) => db.Database.IsNpgsql()
        ? db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(48602345, 1)", token)
        : Task.CompletedTask;

    private static async Task BackfillRootActorListAsync(KernelDb db, CancellationToken token)
    {
        if (!db.Database.IsNpgsql()) return;
        var missing = await db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('"FoundationRootBirths"') IS NOT NULL
                AND to_regclass('"FoundationActorList"') IS NULL AS "Value"
            """).SingleAsync(token);
        if (missing)
        {
            await RequirePreviewInstallSchemaAsync(db, token);
            await InstallRootActorListAsync(db, token);
        }
    }

    private async Task AddGenerationColumns(KernelDb db, CancellationToken token)
    {
        if (Engine is MySqlEngine)
        {
            // MySQL DDL commits implicitly. Keep the marker and live-node check locked on the
            // coordinator connection. These additive columns are inert until the marker advances.
            await using var ddl = create();
            if (ReferenceEquals(db.Database.GetDbConnection(), ddl.Database.GetDbConnection()))
                throw new StoreFormatException("MySQL format migration needs a separate connection for its additive DDL.");
            await AddMySqlColumn("Instances", "NextJobGeneration", "BIGINT NULL");
            await AddMySqlColumn("Messages", "JobGeneration", "BIGINT NOT NULL DEFAULT 0");
            return;

            async Task AddMySqlColumn(string table, string column, string definition)
            {
                try { await ddl.Database.ExecuteSqlRawAsync($"ALTER TABLE `{table}` ADD COLUMN `{column}` {definition}", token); }
                catch (MySqlException ex) when (ex.Number == 1060)
                {
                    // A previous attempt may have prepared the column before its marker rolled back.
                    var nullable = table == "Instances" ? "YES" : "NO";
                    var expectedDefault = table == "Instances" ? null : "0";
                    var existing = await ddl.Database.SqlQuery<ColumnShape>($"""
                        SELECT IS_NULLABLE AS IsNullable, COLUMN_DEFAULT AS DefaultValue, COLUMN_TYPE AS ColumnType,
                               EXTRA AS Extra, GENERATION_EXPRESSION AS GenerationExpression
                        FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE()
                        AND TABLE_NAME = {table} AND COLUMN_NAME = {column}
                        """).SingleAsync(token);
                    if (existing.IsNullable != nullable || existing.DefaultValue != expectedDefault || existing.ColumnType != "bigint" ||
                        existing.Extra.Length != 0 || existing.GenerationExpression.Length != 0)
                        throw new StoreFormatException($"The pre-existing {table}.{column} column has an incompatible shape.");
                }
            }
        }

        await db.Database.ExecuteSqlRawAsync(Q("""ALTER TABLE "Instances" ADD "NextJobGeneration" BIGINT NULL"""), token);
        await db.Database.ExecuteSqlRawAsync(Q("""ALTER TABLE "Messages" ADD "JobGeneration" BIGINT NOT NULL DEFAULT 0"""), token);
    }

    private sealed class ColumnShape
    {
        public string IsNullable { get; set; } = "";
        public string? DefaultValue { get; set; }
        public string ColumnType { get; set; } = "";
        public string Extra { get; set; } = "";
        public string GenerationExpression { get; set; } = "";
    }
}
