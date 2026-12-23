using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.Hosting;
using Elsa.Persistence.EntityFramework;
using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Elsa.ActorFoundation.Store.Schema.Tests;

/// <summary>
/// The engine still installs its own tables. Until it uses the migrations, both routes must create the same schema.
/// A change to the installer's tables fails here until the EF model has it too, with a new migration.
/// Every accepted difference is listed in the test. Two kinds are left out of the comparison: triggers, which ADR 0102
/// removes, and SQLite's STRICT and WITHOUT ROWID, which EF cannot express.
/// </summary>
public sealed class SchemaParityTests
{
    private static readonly BoundScope Tenant = EmbeddedTenant.Bind("schema");

    [Fact]
    public async Task Sqlite_migrations_create_the_tables_the_engine_installs()
    {
        var folder = Directory.CreateTempSubdirectory("elsa-schema-");
        try
        {
            var installed = Path.Combine(folder.FullName, "installed.db");
            await SqliteEmbeddedFoundation.WithFailedDeliveryRecovery(installed, "node", "workflow", (_, _) => new(true), Tenant).InstallShippedAsync(default);
            var migrated = $"Data Source={Path.Combine(folder.FullName, "migrated.db")};Pooling=False";
            await MigrateAsync(new ActorFoundationSqliteDbContext(Options<ActorFoundationSqliteDbContext>(EfProviderNames.Sqlite, migrated)));

            await using var one = new SqliteConnection($"Data Source={installed};Pooling=False;Mode=ReadOnly");
            await using var other = new SqliteConnection(migrated);
            await one.OpenAsync();
            await other.OpenAsync();
            AssertSame(await SchemaDescription.OfSqliteAsync(one), await SchemaDescription.OfSqliteAsync(other),
                // Tables that only the triggers use.
                onlyInstalled: ["FoundationRootOutcomeCommit", "FoundationRootPendingOutcomes"],
                // Written on PostgreSQL only. Both databases get the same tables.
                onlyMigrated: ["column Messages.FoundationSelfContent BLOB"]);
            AssertSame(await SchemaDescription.SqliteChecksAsync(one), await SchemaDescription.SqliteChecksAsync(other),
                onlyInstalled:
                [
                    "FoundationRootOutcomeCommit", "FoundationRootPendingOutcomes",
                    // EF writes a yes or no as 1 or 0. The installer checks it as well.
                    """check FoundationPublicEventHost "ProtectsStarts" IN (0, 1)""",
                    """check FoundationRootResponses "Present" IN (0, 1)""",
                    """check FoundationScheduleLineage "Retired" IN (0, 1)""",
                    """check Instances "Retired" IN (0, 1) AND "Suspended" IN (0, 1)""",
                    """check Messages "Done" IN (0, 1)""",
                    """check Partitions "Died" IN (0, 1)""",
                    // PostgreSQL never had this one.
                    """check FoundationWorkflowHistory "UpdatedAt" > 0""",
                    // The same limits, counted in characters or through a cast.
                    """check FoundationRootResponses length("Payload") <= 16728064 AND ("Present" OR "Payload" IS NULL)""",
                    """check FoundationWorkflowTerminalOutputs length("Output") <= 16752640""",
                    """check FoundationWorkflowTerminalOutputs length(CAST("Names" AS BLOB)) <= 16752640"""
                ],
                onlyMigrated:
                [
                    // As on PostgreSQL.
                    """check FoundationEventStartTargets "Ordinal" > 0""",
                    """check FoundationRootResponses octet_length("Payload") <= 16728064 AND ("Present" OR "Payload" IS NULL)""",
                    """check FoundationWorkflowTerminalOutputs octet_length("Names") <= 16752640""",
                    """check FoundationWorkflowTerminalOutputs octet_length("Output") <= 16752640"""
                ], tables: 0);
            // EF has no foreign key that waits for the commit. One of the six belongs to a trigger's table.
            Assert.Equal(6, await SchemaDescription.SqliteDeferredReferencesAsync(one));
            Assert.Equal(0, await SchemaDescription.SqliteDeferredReferencesAsync(other));
            // Like the installer, the migrations order all text by its bytes.
            Assert.Empty(await SchemaDescription.SqliteLanguageOrderedAsync(one));
            Assert.Empty(await SchemaDescription.SqliteLanguageOrderedAsync(other));
            // Two queries name the index to use.
            foreach (var name in new[] { "IX_FoundationRootInbox_CohortGroups", "IX_FoundationRootInbox_CohortSequence" })
                Assert.True(await HasIndexAsync(other, name), $"A query names the index {name}.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [SkippableFact]
    public async Task PostgreSql_migrations_create_the_tables_the_engine_installs()
    {
        await using var container = await StartAsync();
        await container.ExecScriptAsync("CREATE DATABASE migrated;");
        var installed = container.GetConnectionString();
        var migrated = new NpgsqlConnectionStringBuilder(installed) { Database = "migrated" }.ConnectionString;
        await PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(new DbContextOptionsBuilder<KernelDb>().UseNpgsql(installed).Options,
            "workflow", protectsStarts: true, Tenant, sharedDatabase: false, default);
        await MigrateAsync(new ActorFoundationPostgreSqlDbContext(Options<ActorFoundationPostgreSqlDbContext>(EfProviderNames.PostgreSql, migrated)));

        await using var one = new NpgsqlConnection(installed);
        await using var other = new NpgsqlConnection(migrated);
        await one.OpenAsync();
        await other.OpenAsync();
        const string deferred = " DEFERRABLE INITIALLY DEFERRED";
        var expected = await SchemaDescription.OfPostgreSqlAsync(one);
        // EF has no foreign key that waits for the commit. ADR 0102 names the two writes to reorder before these tables are used.
        Assert.Equal(4, expected.Count(line => line.EndsWith(deferred, StringComparison.Ordinal)));
        AssertSame(expected.Select(line => line.Replace(deferred, "", StringComparison.Ordinal)), await SchemaDescription.OfPostgreSqlAsync(other),
            onlyInstalled:
            [
                // The version of one group of tables. Migrations record versions.
                "FoundationWorkflowHistoryFormat",
                // Objects the engine's SQL still needs. ADR 0102 section 3 says what replaces each.
                "view FoundationRootMessages", "sequence kernel_event_actor", "function kernel_insert_event", "function kernel_actor_list_filter",
                // Numbered by the database either way. The installer's columns also refuse a number from the writer.
                "column FoundationEventStartTargets.Ordinal bigint not null always numbered",
                "column FoundationPublicEventPublications.Ordinal bigint not null always numbered",
                // Both keys stay unique. The model has the same primary key on every database.
                """primary FoundationEventStartTargets btree ("Tenant", "Id")""",
                """unique FoundationEventStartTargets btree ("Ordinal")"""
            ],
            onlyMigrated:
            [
                "column FoundationEventStartTargets.Ordinal bigint not null numbered",
                "column FoundationPublicEventPublications.Ordinal bigint not null numbered",
                """primary FoundationEventStartTargets btree ("Ordinal")""",
                """unique FoundationEventStartTargets btree ("Tenant", "Id")"""
            ]);
        // The installer leaves about 40 text columns to the language of the database. The migrations order all by their bytes.
        Assert.Empty(await SchemaDescription.LanguageOrderedAsync(other));
    }

    private static async Task<bool> HasIndexAsync(SqliteConnection connection, string name)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM sqlite_schema WHERE type = 'index' AND name = $name)";
        command.Parameters.AddWithValue("$name", name);
        return (long)(await command.ExecuteScalarAsync())! == 1;
    }

    /// <summary>Compares two schemas, apart from the named tables or whole lines. Each named one must exist, so that none goes stale.</summary>
    private static void AssertSame(IEnumerable<string> installed, IEnumerable<string> migrated, string[] onlyInstalled, string[] onlyMigrated, int tables = 52)
    {
        var (all, others) = (installed.ToArray(), migrated.ToArray());
        Assert.All(onlyInstalled, accepted => Assert.Contains(all, line => Names(accepted, line)));
        Assert.All(onlyMigrated, accepted => Assert.Contains(accepted, others));
        var left = all.Where(line => !onlyInstalled.Any(accepted => Names(accepted, line))).ToHashSet();
        // Every EF module keeps its migration history and version records beside its own tables.
        var right = others.Where(line => !line.Split(' ', 3)[1].StartsWith("__", StringComparison.Ordinal) && !onlyMigrated.Contains(line)).ToHashSet();
        Assert.Equal(tables, left.Count(line => line.StartsWith("table ", StringComparison.Ordinal)));
        var missing = left.Except(right).Order(StringComparer.Ordinal).Select(line => "only installed: " + line);
        var extra = right.Except(left).Order(StringComparer.Ordinal).Select(line => "only migrated:  " + line);
        var differences = missing.Concat(extra).ToArray();
        Assert.True(differences.Length == 0, string.Join(Environment.NewLine, differences));

        static bool Names(string accepted, string line) => accepted == line || line.Split(' ', 3)[1].Split('.')[0] == accepted;
    }

    private static DbContextOptions<TContext> Options<TContext>(string provider, string connection) where TContext : DbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        EfRelationalProviderBinding.Use(builder, provider, connection, ActorFoundationEfModule.HistoryTableName, typeof(TContext).Assembly.GetName().Name, null);
        return builder.Options;
    }

    private static async Task MigrateAsync(DbContext context)
    {
        await using (context) await context.Database.MigrateAsync();
    }

    private static async Task<PostgreSqlContainer> StartAsync()
    {
        try
        {
            var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await container.StartAsync();
            return container;
        }
        catch (Exception exception) when (Environment.GetEnvironmentVariable("ELSA_ACTOR_FOUNDATION_REQUIRE_POSTGRES") is not ("1" or "true"))
        {
            throw new SkipException($"PostgreSQL unavailable: {exception.Message}");
        }
    }
}
