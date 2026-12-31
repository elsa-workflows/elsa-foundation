using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Persistence.EntityFrameworkCore;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Entities;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Stores;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support;
using Elsa.Secrets.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.MySql.Tests;

[Collection(MySqlContainerCollection.Name)]
public sealed class MySqlEfSecretRecordStoreTests(MySqlContainerFixture fixture)
{
    [Fact]
    public void Production_context_exposes_the_MySQL_provider_model()
    {
        using var context = CreateContext("Server=localhost;Database=unused;User ID=root;Password=root");
        Assert.Equal(SecretsMySqlDbContext.ExpectedProviderName, context.Database.ProviderName);
        var model = context.GetService<IDesignTimeModel>().Model;
        var entity = model.FindEntityType(typeof(SecretRecord))!;
        Assert.Equal(SecretsEfModule.TableName, entity.GetTableName());
        Assert.Equal(SecretsMySqlDbContext.CharacterSet, model.FindAnnotation("MySQL:Charset")?.Value);
        // #1837: per column, never model-wide. OrdinalCollationMigrationTests proves it reaches the schema.
        Assert.Null(model.GetCollation());
        Assert.Null(entity.FindAnnotation(RelationalAnnotationNames.Collation)?.Value);
        Assert.Equal(EfOrdinalCollation.MySql, entity.FindProperty(nameof(SecretRecord.NormalizedName))!.GetCollation());
        Assert.Null(entity.FindProperty(nameof(SecretRecord.Payload))!.GetCollation());
        Assert.Equal("json", entity.FindProperty(nameof(SecretRecord.Payload))!.GetColumnType());
        Assert.Equal("bigint", entity.FindProperty(nameof(SecretRecord.MaxActiveVersionExpiresAt))!.GetColumnType());
        Assert.Equal("varbinary(16)", entity.FindProperty(nameof(SecretRecord.ConcurrencyToken))!.GetColumnType());
    }

    [Fact]
    public void The_MySQL_feature_selects_the_MySQL_context_and_EF_record_store()
    {
        var services = new ServiceCollection();
        new SecretsEntityFrameworkCoreFeature
        {
            Provider = "MySql",
            ConnectionString = "Server=localhost;Database=unused;User ID=root;Password=root"
        }.ConfigureServices(services);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        Assert.IsType<SecretsMySqlDbContext>(scope.ServiceProvider.GetRequiredService<SecretsDbContext>());
        Assert.IsType<EfSecretRecordStore>(scope.ServiceProvider.GetRequiredService<ISecretRecordStore>());
    }

    [SkippableFact]
    public async Task The_MySQL_record_store_supports_normalized_queries_rollback_and_concurrency_checks()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "Docker unavailable.");
        var connectionString = await fixture.CreateIsolatedDatabaseAsync();
        await using var context = CreateContext(connectionString);
        Assert.True(await context.Database.EnsureCreatedAsync());

        var recordStore = new EfSecretRecordStore(context);
        var original = Secret("tenant-a", "payments.api", "alpha", "Finance");
        Assert.True(await recordStore.TryAddAsync(original));
        Assert.False(await recordStore.TryAddAsync(Secret("tenant-a", "payments.api", "duplicate")));
        var storedAlpha = await recordStore.FindAsync("tenant-a", "payments.api");
        Assert.Equal("alpha", storedAlpha?.GetLatestActiveVersion(DateTimeOffset.UnixEpoch)?.Payload.Value);

        var renamed = (await recordStore.FindWithRevisionAsync("tenant-a", "payments.api"))!;
        renamed.Secret.DisplayName = "Payments API";
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await recordStore.SaveAsync(renamed.Secret, renamed.Revision)).Status);
        var page = await recordStore.ListPageAsync("tenant-a", new SecretRecordStoreListRequest(search: "payments", scope: "FINANCE"));
        Assert.Equal("payments.api", Assert.Single(page.Items).Name);
        Assert.Equal("Payments API", page.Items[0].DisplayName);

        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            Assert.True(await recordStore.TryAddAsync(Secret("tenant-a", "rolled-back", "transient")));
            await transaction.RollbackAsync();
        }
        Assert.Null(await recordStore.FindAsync("tenant-a", "rolled-back"));

        await using var first = CreateContext(connectionString);
        await using var second = CreateContext(connectionString);
        var firstRevision = await new EfSecretRecordStore(first)
            .FindWithRevisionAsync("tenant-a", "payments.api");
        var secondRevision = await new EfSecretRecordStore(second)
            .FindWithRevisionAsync("tenant-a", "payments.api");
        firstRevision!.Secret.DisplayName = "First writer";
        secondRevision!.Secret.DisplayName = "Stale writer";
        var firstResult = await new EfSecretRecordStore(first)
            .SaveAsync(firstRevision.Secret, firstRevision.Revision);
        var staleResult = await new EfSecretRecordStore(second)
            .SaveAsync(secondRevision.Secret, secondRevision.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, firstResult.Status);
        Assert.Equal(SecretRevisionSaveStatus.Conflict, staleResult.Status);
        Assert.Equal("First writer", (await recordStore.FindAsync("tenant-a", "payments.api"))!.DisplayName);
    }

    [SkippableFact]
    public async Task A_deleted_name_is_free_while_the_key_admits_one_row_holding_the_name_on_mysql()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "Docker unavailable.");
        var connectionString = await fixture.CreateIsolatedDatabaseAsync();
        await using var context = CreateMigratingContext(connectionString);
        await EfDatabaseMigrator.ApplyAsync(context, SecretsMySqlDbContext.ExpectedProviderName);
        await using var bypass = CreateMigratingContext(connectionString);

        await SecretNameReuseScenario.RunAsync(context, bypass);
    }

    private static SecretsMySqlDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<SecretsMySqlDbContext>()
            .UseMySQL(connectionString)
            .Options);

    /// <summary>A context that applies the module's own MySQL migration chain, into its own history table.</summary>
    private static SecretsMySqlDbContext CreateMigratingContext(string connectionString) =>
        new(new DbContextOptionsBuilder<SecretsMySqlDbContext>()
            .UseMySQL(connectionString, mySql => mySql
                .MigrationsAssembly(typeof(SecretsMySqlDbContext).Assembly.GetName().Name)
                .MigrationsHistoryTable(SecretsEfModule.HistoryTableName))
            .Options);

    private static Secret Secret(string tenant, string name, string value, string? scope = null) => new()
    {
        Id = SecretTestIds.Next(),
        TenantId = tenant,
        Name = name,
        DisplayName = name == "payments.api" ? "Payments API" : name,
        Scope = scope,
        TypeName = SecretTypeNames.Text,
        StoreName = SecretStoreNames.Encrypted,
        Status = SecretStatus.Active,
        CreatedAt = DateTimeOffset.UtcNow,
        Versions = [new SecretVersion { Version = 1, Payload = SecretPayload.FromValue(value) }]
    };
}
