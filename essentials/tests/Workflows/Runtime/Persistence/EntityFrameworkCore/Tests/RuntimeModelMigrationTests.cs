using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Configuration;
using System.Data.Common;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

public sealed partial class RuntimeModelMigrationTests
{
    [SkippableFact]
    public async Task Additive_model_tables_upgrade_an_actual_legacy_store_without_changing_any_legacy_rows()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "HostingBaseline", "runtime.sqlite.gz");
        Skip.IfNot(File.Exists(fixture), "The captured hosting-baseline store is not in this checkout.");
        Assert.Equal("3fcd6e38a968d05026a2c57a188f5d5c9d6fdbc313afd9ce19c82ad3e2b21416",
            Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(fixture))));
        var directory = Directory.CreateTempSubdirectory("elsa-model-schema-upgrade-");
        try
        {
            var path = Path.Combine(directory.FullName, "runtime.db");
            await using (var input = new GZipStream(File.OpenRead(fixture), CompressionMode.Decompress))
            await using (var output = File.Create(path)) await input.CopyToAsync(output);
            var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
            await using var connection = new SqliteConnection(connectionString); await connection.OpenAsync();
            var before = await LegacyRows(connection);
            Assert.NotEmpty(before);
            Assert.DoesNotContain(RuntimeModelStateEfModule.StateTable, before.Keys);
            var history = await History(connection);
            Assert.Equal(["20261017151421_Initial"], history);
            await using (var captured = connection.CreateCommand())
            {
                captured.CommandText = $"SELECT COUNT(*) FROM \"{RuntimePostCommitOutboxEfModule.TableName}\" WHERE SchemaVersion = '2.0.0' AND WorkflowExecutionId IS NOT NULL";
                Assert.Equal(239L, (long)(await captured.ExecuteScalarAsync())!);
            }
            await using (var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>()
                .UseSqlite(connection, sql => sql.MigrationsHistoryTable(RuntimeEfModule.HistoryTableName)).Options))
            {
                Assert.False(context.Database.HasPendingModelChanges());
                await context.Database.MigrateAsync();
            }
            var after = await LegacyRows(connection);
            foreach (var (table, digest) in before) Assert.Equal(digest, after[table]);
            Assert.Equal(before.Count + 26, after.Count);
            Assert.Contains("UserTasks", after.Keys); Assert.Contains("UserTaskForms", after.Keys);
            Assert.Contains(RuntimeModelStateEfModule.StateTable, after.Keys);
            Assert.Contains(RuntimeModelStateEfModule.InputTable, after.Keys);
            foreach (var table in new[] { "elsa_runtime_standalone_triggers", "elsa_runtime_trigger_subscriptions", "elsa_runtime_trigger_mutations", "elsa_runtime_ingress_reservations" })
                Assert.Contains(table, after.Keys);
            var upgradedHistory = await History(connection);
            Assert.Equal(history, upgradedHistory.Take(history.Length));
            Assert.Equal(["ModelExecutionState", "ModelMaterialKind", "UserTasks", "OutboxClaimDeliveredAt", "StandaloneTriggers", "RunHistoryTimeline", "VariableLifecycleInspection", "TimerHistoryOwnership",
                "KernelScheduleOccurrences", "KernelScheduleControls", "KernelScheduleOccurrenceRetirement", "KernelExecutablePins",
                "KernelScheduleControlOrder", "KernelScheduleControlScanStamp", "KernelScheduleCutover", "KernelExecutablePinScan", "KernelEventPublications",
                "KernelEventPublicationOrder", "AuthoredEventCohorts", "StampAuthoredEventCohorts", "KernelExecutableProtections",
                "RegisteredWaitAcknowledgments"], upgradedHistory.Skip(history.Length).Select(x => x[(x.LastIndexOf('_') + 1)..]));
            await using (var absentTimerHistory = connection.CreateCommand())
            {
                absentTimerHistory.CommandText = $"SELECT COUNT(*) FROM \"{RuntimeOperationalStateEfModule.DurableTimerTableName}\" WHERE HistoryRevision != 0 OR HistoryPending != 0 OR HistoryRetired != 0";
                Assert.Equal(0L, (long)(await absentTimerHistory.ExecuteScalarAsync())!);
                absentTimerHistory.CommandText = $"SELECT COUNT(*) FROM \"{RuntimeOperationalStateEfModule.ExecutionLivenessTableName}\" WHERE TimerHistoryOwnerJson IS NOT NULL";
                Assert.Equal(0L, (long)(await absentTimerHistory.ExecuteScalarAsync())!);
            }
            // Adding storage cannot invent capture or first-occurrence evidence for saved legacy runs.
            foreach (var table in new[] { RuntimeHistoryProjectionSchema.HeadTable, RuntimeHistoryProjectionSchema.EventTable,
                RuntimeHistoryProjectionSchema.BookmarkTable, RuntimeHistoryProjectionSchema.BookmarkCountTable, RuntimeHistoryProjectionSchema.ActivityTable,
                RuntimeHistoryOccurrenceEntityConfiguration.OccurrenceTable, RuntimeHistoryOccurrenceEntityConfiguration.MembershipTable,
                RuntimeHistoryOccurrenceEntityConfiguration.CounterTable, RuntimeKernelScheduleOccurrenceEfModule.TableName,
                RuntimeKernelScheduleControlEfModule.TableName, RuntimeKernelExecutablePinEfModule.TableName, "elsa_runtime_kernel_schedule_control_scan",
                RuntimeKernelScheduleControlEfModule.CutoverTableName, "elsa_runtime_kernel_executable_pin_scan", RuntimeKernelEventPublicationEfModule.TableName,
                "elsa_runtime_authored_event_cohort", RuntimeRegisteredWaitAcknowledgmentEfModule.TableName })
            {
                Assert.Contains(table, after.Keys);
                await using var historyRows = connection.CreateCommand(); historyRows.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
                Assert.Equal(0L, (long)(await historyRows.ExecuteScalarAsync())!);
            }
            await using (var nativeKinds = connection.CreateCommand())
            {
                nativeKinds.CommandText = $"SELECT COUNT(*) FROM \"{RuntimeArtifactEfModule.WorkflowExecutableTableName}\" WHERE IsModelMaterial <> 0";
                Assert.Equal(0L, (long)(await nativeKinds.ExecuteScalarAsync())!);
            }
            // A legacy outbox row has no claim delivery time, so a drain's listing never returns it as a new delivery.
            await using (var claimDeliveries = connection.CreateCommand())
            {
                claimDeliveries.CommandText = $"SELECT COUNT(*) FROM \"{RuntimePostCommitOutboxEfModule.TableName}\" WHERE ClaimDeliveredAtUtcTicks IS NOT NULL";
                Assert.Equal(0L, (long)(await claimDeliveries.ExecuteScalarAsync())!);
            }
            // Spec 1229: legacy activity rows get no commit range or lost-update count; inspection reads them as unnumbered.
            await using (var lifecycleColumns = connection.CreateCommand())
            {
                lifecycleColumns.CommandText = $"SELECT COUNT(*) FROM \"{RuntimeActivityExecutionEfModule.ActivityExecutionStateTableName}\" WHERE FirstCommitSequence IS NOT NULL OR LastCommitSequence IS NOT NULL OR LostUpdateWarningCount IS NOT NULL";
                Assert.Equal(0L, (long)(await lifecycleColumns.ExecuteScalarAsync())!);
            }
            await using (var workflowSources = connection.CreateCommand())
            {
                workflowSources.CommandText = $"SELECT COUNT(*) FROM \"{RuntimePostCommitOutboxEfModule.TableName}\" WHERE SchemaVersion = '2.0.0' AND WorkflowExecutionId IS NOT NULL AND SourceKind IS NULL AND SourceId IS NULL AND TriggerIdHash IS NULL AND SourceKeyHash IS NULL";
                Assert.Equal(239L, (long)(await workflowSources.ExecuteScalarAsync())!);
            }
            // Schema upgrade only: no execution is resumed and no direct-host acceptance is implied.
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task<string[]> History(DbConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT MigrationId FROM \"{RuntimeEfModule.HistoryTableName}\" ORDER BY MigrationId";
        await using var reader = await command.ExecuteReaderAsync();
        var ids = new List<string>(); while (await reader.ReadAsync()) ids.Add(reader.GetString(0)); return ids.ToArray();
    }

    private static async Task<Dictionary<string, string>> LegacyRows(DbConnection connection)
    {
        var tables = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) if (reader.GetString(0) != RuntimeEfModule.HistoryTableName) tables.Add(reader.GetString(0));
        }
        var result = new Dictionary<string, string>();
        foreach (var table in tables)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table.Replace("\"", "\"\"")}\"";
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                // Compare every original column; the newly added columns are verified separately above.
                var columns = Enumerable.Range(0, reader.FieldCount).Where(i =>
                    (table != RuntimeArtifactEfModule.WorkflowExecutableTableName || reader.GetName(i) != "IsModelMaterial") &&
                    (table != RuntimePostCommitOutboxEfModule.TableName || reader.GetName(i) is not ("ClaimDeliveredAtUtcTicks" or "SourceId" or "SourceKeyHash" or "SourceKind" or "TriggerIdHash")) &&
                    (table != RuntimeActivityExecutionEfModule.ActivityExecutionStateTableName ||
                     reader.GetName(i) is not ("FirstCommitSequence" or "LastCommitSequence" or "LostUpdateWarningCount")) &&
                    (table != RuntimeOperationalStateEfModule.DurableTimerTableName || reader.GetName(i) is not ("HistoryRevision" or "HistoryPending" or "HistoryRetired")) &&
                    (table != RuntimeOperationalStateEfModule.ExecutionLivenessTableName || reader.GetName(i) != "TimerHistoryOwnerJson"))
                    .OrderBy(reader.GetName, StringComparer.Ordinal).ToArray();
                // SQLite rebuilds can change physical column ordinals. Bind every exact value to its original
                // column name so reordered columns neither fabricate a mismatch nor hide swapped data.
                var row = columns.Select(i => new KeyValuePair<string, object?>(reader.GetName(i),
                    reader.IsDBNull(i) ? null : reader.GetValue(i))).ToArray();
                rows.Add(JsonSerializer.Serialize(row));
            }
            rows.Sort(StringComparer.Ordinal);
            result[table] = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows)));
        }
        return result;
    }
}
