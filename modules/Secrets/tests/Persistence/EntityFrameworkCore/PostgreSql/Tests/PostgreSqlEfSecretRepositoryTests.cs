using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.EntityFramework.Tooling;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Persistence.EntityFrameworkCore;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Stores;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.PostgreSql.Tests;

[Collection(PostgresContainerCollection.Name)]
public sealed class PostgreSqlEfSecretRepositoryTests(PostgresContainerFixture fixture)
{
    /// <summary>The provider selector the CLI takes, which is the module's own <c>[EfModule]</c> provider name.</summary>
    private const string Provider = "PostgreSql";

    [Fact]
    public void UseNpgsql_sets_the_provider_history_table_when_the_engine_is_loaded()
    {
        var builder = new DbContextOptionsBuilder();
        EfRelationalProviderBinding.UseNpgsql(
            builder,
            "Host=localhost;Database=x;Username=postgres;Password=postgres",
            SecretsEfModule.HistoryTableName,
            typeof(SecretsPostgreSqlDbContext).Assembly.GetName().Name);

        var relational = builder.Options.Extensions.OfType<RelationalOptionsExtension>().SingleOrDefault()
                         ?? throw new InvalidOperationException("Npgsql binding did not install a relational extension.");
        Assert.Equal(SecretsEfModule.HistoryTableName, relational.MigrationsHistoryTableName);
        Assert.Contains("Npgsql", relational.GetType().Name, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task Migrate_crud_revision_and_search_work_on_postgres()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "Docker unavailable.");
        var connectionString = await fixture.CreateIsolatedDatabaseAsync();
        await using var context = CreateContext(connectionString);
        var repository = new EfSecretRepository(context);
        await EfDatabaseMigrator.ApplyAsync(context, SecretsPostgreSqlDbContext.ExpectedProviderName);

        Assert.True(await repository.TryAddAsync(Secret("tenant-a", "payments.api", "alpha", "Payments API")));
        Assert.False(await repository.TryAddAsync(Secret("tenant-a", "payments.api", "duplicate")));

        var current = await repository.FindWithRevisionAsync("tenant-a", "payments.api");
        current!.Secret.DisplayName = "updated";
        var saved = await repository.SaveAsync(current.Secret, current.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, saved.Status);
        var stale = await repository.SaveAsync(current.Secret, current.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Conflict, stale.Status);

        var page = await repository.ListPageAsync(
            "tenant-a",
            new SecretRepositoryListRequest(search: "PAYMENTS", take: 10));
        Assert.Equal("payments.api", Assert.Single(page.Items).Name);
        Assert.Equal("updated", page.Items[0].DisplayName);

        var plusTwo = new DateTimeOffset(2026, 8, 16, 14, 0, 0, TimeSpan.FromHours(2));
        Assert.True(await repository.TryAddAsync(Secret("tenant-a", "offset.future", "v", expiresAt: plusTwo)));
        var now = new DateTimeOffset(2026, 8, 16, 10, 30, 0, TimeSpan.FromHours(-1));
        var active = await repository.ListPageAsync(
            "tenant-a",
            new SecretRepositoryListRequest(activeOnly: true, now: now, take: 10));
        Assert.Contains(active.Items, secret => secret.Name == "offset.future");

        var longScope = new string('s', 100) + "München";
        await repository.TryAddAsync(Secret("tenant-a", "long.lookup", "long", scope: longScope));
        Assert.Contains(
            (await repository.ListPageAsync(
                "tenant-a",
                new SecretRepositoryListRequest(scope: longScope.ToUpperInvariant()))).Items,
            secret => secret.Name == "long.lookup");
    }

    [SkippableFact]
    public async Task Provider_guard_refuses_a_postgres_context_when_sqlite_is_expected()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "Docker unavailable.");
        var connectionString = await fixture.CreateIsolatedDatabaseAsync();
        await using var context = CreateContext(connectionString);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EfDatabaseMigrator.ApplyAsync(context, SecretsSqliteDbContext.ExpectedProviderName));
        Assert.Contains(SecretsPostgreSqlDbContext.ExpectedProviderName, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The whole out-of-process operator path against a live PostgreSQL server (#1878): the real
    /// <c>dotnet elsa persistence</c> tool — a separate process, against a built host's output — applies this
    /// module's compiled migrations, and leaves a database that takes a secret and that both the tool and a fresh runtime
    /// <c>Validate</c> accept.
    /// </summary>
    /// <remarks>
    /// The connection hygiene is the reason this stays a real subprocess against a real server rather than an
    /// in-process call: a driver, not this repository's code, is what would echo a credential back, and only a
    /// live connection produces one. Both transports the tool accepts are exercised — the value in the child's
    /// environment, then the value on its stdin — and both streams are checked before anything else about the run.
    /// </remarks>
    [SkippableFact]
    public async Task Real_operator_apply_then_fresh_runtime_validate_uses_the_postgres_artifact()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "Docker unavailable.");
        var connectionString = await fixture.CreateIsolatedDatabaseAsync();
        await using (var emptyDatabase = CreateContext(connectionString))
        {
            var exception = await Assert.ThrowsAsync<EfPendingMigrationsException>(() =>
                EfDatabaseMigrator.ApplyAsync(
                    emptyDatabase,
                    SecretsPostgreSqlDbContext.ExpectedProviderName,
                    EfMigratePolicy.Validate));
            Assert.All(emptyDatabase.Database.GetMigrations(), migration => Assert.Contains(migration, exception.Message, StringComparison.Ordinal));
        }

        var installed = PersistenceCliProcessRunner.Run(
            "apply",
            Provider,
            connectionString,
            ConnectionTransport.Environment);
        AssertNothingSensitiveWasWritten(installed, connectionString, "apply");
        Assert.True(installed.ExitCode == EfToolingExitCode.Success, installed.Describe());

        await using (var writer = CreateContext(connectionString))
        {
            Assert.Equal(writer.Database.GetMigrations(), await writer.Database.GetAppliedMigrationsAsync());
            Assert.True(await TableExistsAsync(writer, SecretsEfModule.TableName));
            Assert.True(await TableExistsAsync(writer, SecretsEfModule.HistoryTableName));

            Assert.True(await new EfSecretRepository(writer).TryAddAsync(Secret("tenant-a", "payments.api", "value")));
        }

        var validated = PersistenceCliProcessRunner.Run(
            "validate",
            Provider,
            connectionString,
            ConnectionTransport.Stdin);
        AssertNothingSensitiveWasWritten(validated, connectionString, "validate");
        Assert.True(validated.ExitCode == EfToolingExitCode.Success, validated.Describe());

        await using var context = CreateContext(connectionString);
        Assert.Equal(EfProviderNames.PostgreSql, context.Database.ProviderName);
        Assert.Same(typeof(SecretsPostgreSqlDbContext).Assembly, context.GetService<IMigrationsAssembly>().Assembly);
        Assert.NotNull(await new EfSecretRepository(context).FindAsync("tenant-a", "payments.api"));
        await EfDatabaseMigrator.ApplyAsync(
            context,
            SecretsPostgreSqlDbContext.ExpectedProviderName,
            EfMigratePolicy.Validate);
    }

    [SkippableFact]
    public async Task A_deleted_name_is_free_while_the_key_admits_one_row_holding_the_name_on_postgres()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "Docker unavailable.");
        var connectionString = await fixture.CreateIsolatedDatabaseAsync();
        await using var context = CreateContext(connectionString);
        await EfDatabaseMigrator.ApplyAsync(context, SecretsPostgreSqlDbContext.ExpectedProviderName);
        await using var bypass = CreateContext(connectionString);

        await SecretNameReuseScenario.RunAsync(context, bypass);
    }

    private static SecretsPostgreSqlDbContext CreateContext(
        string connectionString,
        params IInterceptor[] interceptors)
    {
        var builder = Options(connectionString);
        if (interceptors.Length > 0)
            builder.AddInterceptors(interceptors);

        return new SecretsPostgreSqlDbContext(builder.Options);
    }

    private static DbContextOptionsBuilder<SecretsPostgreSqlDbContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<SecretsPostgreSqlDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsAssembly(typeof(SecretsPostgreSqlDbContext).Assembly.GetName().Name)
                .MigrationsHistoryTable(SecretsEfModule.HistoryTableName));

    private static async Task<bool> TableExistsAsync(SecretsPostgreSqlDbContext context, string table)
    {
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = @table)";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "table";
        parameter.Value = table;
        command.Parameters.Add(parameter);
        return Convert.ToBoolean(await command.ExecuteScalarAsync());
    }

    /// <summary>
    /// Neither stream carried the connection string or its password. Asserted before any assertion that
    /// reports a captured stream, so a failure below can never be the thing that prints the credential.
    /// </summary>
    private static void AssertNothingSensitiveWasWritten(CliResult run, string connectionString, string command)
    {
        var password = new NpgsqlConnectionStringBuilder(connectionString).Password;
        Assert.False(
            ContainsSensitiveConnectionData(run.Output, connectionString, password),
            $"The operator wrote sensitive PostgreSQL connection data to stdout on '{command}'.");
        Assert.False(
            ContainsSensitiveConnectionData(run.Error, connectionString, password),
            $"The operator wrote sensitive PostgreSQL connection data to stderr on '{command}'.");
    }

    private static bool ContainsSensitiveConnectionData(string text, string connectionString, string? password) =>
        text.Contains(connectionString, StringComparison.Ordinal) ||
        (!string.IsNullOrEmpty(password) && text.Contains(password, StringComparison.Ordinal));

    private static Secret Secret(
        string tenantId,
        string name,
        string value,
        string? displayName = null,
        DateTimeOffset? expiresAt = null,
        string? scope = null) => new()
    {
        TenantId = tenantId,
        Name = name,
        DisplayName = displayName ?? name,
        TypeName = SecretTypeNames.Text,
        StoreName = SecretStoreNames.Encrypted,
        Scope = scope,
        Versions =
        [
            new SecretVersion
            {
                Version = 1,
                Status = SecretStatus.Active,
                ExpiresAt = expiresAt,
                Payload = SecretPayload.FromValue(value)
            }
        ]
    };
}
