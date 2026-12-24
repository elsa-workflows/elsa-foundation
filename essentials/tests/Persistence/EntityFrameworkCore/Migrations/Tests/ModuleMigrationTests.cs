using CShells.Features;
using CShells.Lifecycle;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Activities.Design.Persistence.EntityFrameworkCore;
using Elsa.Activities.Design.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests;

public sealed class ModuleMigrationTests : IDisposable
{
    private readonly string databasePath = Path.Combine(Path.GetTempPath(), $"elsa-ef-migrations-{Guid.NewGuid():N}.db");

    private string ConnectionString => $"Data Source={databasePath};Pooling=False";

    public static TheoryData<string> Providers() => [.. ModuleContextCatalog.Providers];

    [Theory]
    [MemberData(nameof(Providers))]
    public void Every_module_context_has_migrations_that_match_its_model(string provider)
    {
        var contexts = ModuleContextCatalog.Contexts(provider);
        Assert.NotEmpty(contexts);
        foreach (var type in contexts)
        {
            // Building the model never opens this placeholder connection.
            using var context = ModuleContextCatalog.Create(type, ModuleContextCatalog.PlaceholderConnection(provider));
            Assert.True(context.Database.GetMigrations().Any(), $"{type.Name} has no migrations. Run tools/ef/generate-module-migrations.sh.");
            Assert.False(context.Database.HasPendingModelChanges(), $"{type.Name} has model changes without a migration. Run tools/ef/generate-module-migrations.sh.");
        }
    }

    // The no-op qualified-link migration shares the issuer migration's frozen target model.
    // Compare EF's actual initialized metadata, including provider annotations and SQL types.
    [Theory]
    [MemberData(nameof(Providers))]
    public void The_latest_IAM_migration_retains_the_complete_IAM_schema(string provider)
    {
        var type = Assert.Single(ModuleContextCatalog.Contexts(provider),
            context => context.Name.StartsWith("IdentityIam", StringComparison.Ordinal));
        using var context = ModuleContextCatalog.Create(type, ModuleContextCatalog.PlaceholderConnection(provider));
        var migrations = context.GetService<IMigrationsAssembly>();
        var latest = migrations.Migrations.Last();
        var target = migrations.CreateMigration(latest.Value, context.Database.ProviderName!).TargetModel;
        var initialized = context.GetService<IModelRuntimeInitializer>().Initialize(target, designTime: true);
        var current = context.GetService<IDesignTimeModel>().Model;
        Assert.False(context.GetService<IMigrationsModelDiffer>().HasDifferences(
                initialized.GetRelationalModel(), current.GetRelationalModel()),
            $"{type.Name}: {latest.Key} does not describe the complete IAM schema.");
    }

    // A snapshot can merge cleanly while a concurrent incremental migration still describes the old schema.
    // Future migration safety checks read that migration's target model, so it must retain the complete schema.
    [Theory]
    [MemberData(nameof(Providers))]
    public void The_latest_runtime_migration_retains_the_complete_runtime_schema(string provider)
    {
        var type = Assert.Single(ModuleContextCatalog.Contexts(provider), type => typeof(RuntimeDbContext).IsAssignableFrom(type));
        using var context = ModuleContextCatalog.Create(type, ModuleContextCatalog.PlaceholderConnection(provider));
        var migrations = context.GetService<IMigrationsAssembly>();
        var latest = migrations.Migrations.Last();
        var target = migrations.CreateMigration(latest.Value, context.Database.ProviderName!).TargetModel;
        var initialized = context.GetService<IModelRuntimeInitializer>().Initialize(target, designTime: true);
        var current = context.GetService<IDesignTimeModel>().Model;
        Assert.False(context.GetService<IMigrationsModelDiffer>().HasDifferences(initialized.GetRelationalModel(), current.GetRelationalModel()),
            $"{type.Name}: {latest.Key} does not describe the complete runtime schema.");
    }

    /// <summary>
    /// The Secrets migration that frees a deleted secret's name has to move the key onto the tombstone on every provider.
    /// MySql.EntityFrameworkCore generates no SQL for DropPrimaryKey or AddPrimaryKey, so a migration relying on them
    /// there applies, is recorded, and leaves the old key refusing every reused name. The script shows that without a
    /// database.
    /// </summary>
    [Theory]
    [MemberData(nameof(Providers))]
    public void Secrets_name_reuse_migration_moves_the_key_onto_the_tombstone(string provider)
    {
        var type = ModuleContextCatalog.Contexts(provider).Single(context => context.Name.StartsWith("Secrets", StringComparison.Ordinal));
        using var context = ModuleContextCatalog.Create(type, ModuleContextCatalog.PlaceholderConnection(provider));
        var migrations = context.Database.GetMigrations().ToArray();
        var reuse = Assert.Single(migrations, migration => migration.EndsWith("_FreeNameOnDelete", StringComparison.Ordinal));

        var script = context.GetService<IMigrator>().GenerateScript(migrations[Array.IndexOf(migrations, reuse) - 1], reuse);

        Assert.Matches(@"PRIMARY KEY \(\W?TenantId\W?, \W?NormalizedName\W?, \W?Tombstone\W?\)", script);
    }

    /// <summary>
    /// A value-converted collection without a value comparer is compared by reference, so EF never sees an in-place
    /// change and silently skips the write; EF reports it only as warning 10620. Every module model must build with
    /// that warning raised as an error.
    /// </summary>
    [Theory]
    [MemberData(nameof(Providers))]
    public void Every_module_context_gives_converted_collections_a_value_comparer(string provider)
    {
        foreach (var type in ModuleContextCatalog.Contexts(provider))
        {
            using var context = ModuleContextCatalog.Create(
                type,
                ModuleContextCatalog.PlaceholderConnection(provider),
                // Only this test needs these settings, so they stay out of EF's cache of at most twenty providers per process.
                options => options.EnableServiceProviderCaching(false)
                    .ConfigureWarnings(warnings => warnings.Throw(CoreEventId.CollectionWithoutComparer)));
            var failure = Record.Exception(() => context.Model);
            Assert.True(failure is null, $"{type.Name}: {failure?.Message}");
        }
    }

    [Fact]
    public void Every_module_derives_one_context_per_provider()
    {
        var bases = ModuleContextCatalog.AllContexts().GroupBy(type => type.BaseType!);
        Assert.All(bases, group => Assert.Equal(
            group.Key == typeof(ActorFoundationDbContext) ? ["PostgreSql", "Sqlite"] : ModuleContextCatalog.Providers.Order(),
            group.Select(ModuleContextCatalog.ProviderOf).Order()));
    }

    [Fact]
    public async Task Every_sqlite_module_installs_into_one_fresh_database_with_its_own_history()
    {
        await ModuleContextCatalog.InstallAllAsync("Sqlite", ConnectionString);
    }

    [Fact]
    public async Task Shared_resource_module_selection_installs_only_its_migration_histories()
    {
        var selected = new[]
        {
            "Activities.Design", "Workflows.Design", "Workflows.Publishing", "Workflows.Runtime"
        };
        var descriptors = EfModuleCatalog.Discover(ModuleContextCatalog.Modules)
            .Where(descriptor => selected.Contains(descriptor.Name, StringComparer.Ordinal))
            .OrderBy(descriptor => descriptor.Name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(selected.Order(StringComparer.Ordinal), descriptors.Select(descriptor => descriptor.Name));

        await InstallModulesAsync(descriptors, ConnectionString);
        var installedHistoryTables = await ReadHistoryTablesAsync(ConnectionString);

        Assert.Equal(descriptors.Select(descriptor => descriptor.HistoryTableName).Order(StringComparer.Ordinal),
            installedHistoryTables.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Separate_diagnostics_migrations_install_only_on_the_selected_target()
    {
        string[] primaryNames = ["Activities.Design", "Workflows.Design", "Workflows.Publishing", "Workflows.Runtime"];
        string[] diagnosticsNames = ["Diagnostics.StructuredLogs", "Diagnostics.OpenTelemetry"];
        var modules = EfModuleCatalog.Discover(ModuleContextCatalog.Modules);
        var primary = modules.Where(descriptor => primaryNames.Contains(descriptor.Name, StringComparer.Ordinal)).ToArray();
        var diagnostics = modules.Where(descriptor => diagnosticsNames.Contains(descriptor.Name, StringComparer.Ordinal)).ToArray();
        Assert.Equal(primaryNames.Length, primary.Length);
        Assert.Equal(diagnosticsNames.Length, diagnostics.Length);

        var diagnosticsPath = Path.Join(Path.GetTempPath(), $"elsa-ef-diagnostics-{Guid.NewGuid():N}.db");
        var diagnosticsConnection = $"Data Source={diagnosticsPath};Pooling=False";
        try
        {
            await InstallModulesAsync(primary, ConnectionString);
            await InstallModulesAsync(diagnostics, diagnosticsConnection);

            Assert.Equal(primary.Select(x => x.HistoryTableName).Order(StringComparer.Ordinal),
                (await ReadHistoryTablesAsync(ConnectionString)).Order(StringComparer.Ordinal));
            Assert.Equal(diagnostics.Select(x => x.HistoryTableName).Order(StringComparer.Ordinal),
                (await ReadHistoryTablesAsync(diagnosticsConnection)).Order(StringComparer.Ordinal));
        }
        finally
        {
            if (File.Exists(diagnosticsPath))
                File.Delete(diagnosticsPath);
        }
    }

    [Fact]
    public async Task Validate_refuses_a_database_with_pending_migrations_until_they_are_applied()
    {
        await using var context = ModuleContextCatalog.Create(typeof(WorkflowsDesignSqliteDbContext), ConnectionString);

        await Assert.ThrowsAsync<EfPendingMigrationsException>(() =>
            EfDatabaseMigrator.ApplyAsync(context, EfProviderNames.Sqlite, EfMigratePolicy.Validate));
        await EfDatabaseMigrator.ApplyAsync(context, EfProviderNames.Sqlite, EfMigratePolicy.AutoMigrate);
        await EfDatabaseMigrator.ApplyAsync(context, EfProviderNames.Sqlite, EfMigratePolicy.Validate);
    }

    [Fact]
    public async Task Shell_initialization_applies_a_module_through_its_registered_migrator()
    {
        var services = new ServiceCollection();
        services.AddActivitiesDesignEntityFrameworkCore(new() { Provider = "Sqlite", ConnectionString = ConnectionString });
        services.AddEfModuleMigrations<ActivitiesDesignDbContext>("Sqlite");
        services.AddEfModuleMigrations<ActivitiesDesignDbContext>("Sqlite");
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // The binding validator initializes alongside the migrator; repeat registration still keeps one migrator.
        Assert.Single(provider.GetServices<ShellInitializerRegistration>(),
            registration => registration.InitializerType == typeof(EfModuleMigrator<ActivitiesDesignDbContext>));
        await using (var startup = provider.CreateAsyncScope())
            foreach (var initializer in startup.ServiceProvider.GetServices<IShellInitializer>())
                await initializer.InitializeAsync();

        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ActivitiesDesignDbContext>();
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, await context.ActivityDefinitions.CountAsync());
    }

    [Fact]
    public async Task Validate_mode_stops_shell_initialization_before_a_stale_module_is_used()
    {
        var services = new ServiceCollection();
        services.AddActivitiesDesignEntityFrameworkCore(new() { Provider = "Sqlite", ConnectionString = ConnectionString });
        services.AddEfModuleMigrations<ActivitiesDesignDbContext>("Sqlite");
        services.Configure<EfMigrateOptions>(options => options.Policy = EfMigratePolicy.Validate);
        await using var provider = services.BuildServiceProvider();

        await Assert.ThrowsAsync<EfPendingMigrationsException>(() => provider.GetRequiredService<IShellInitializer>().InitializeAsync());
    }

    // Kept beside the composition test: ordering, migrations run in the Prepare phase, ahead of shell tasks.
    [Fact]
    public void Migrations_are_registered_in_the_prepare_phase_ahead_of_shell_tasks()
    {
        var services = new ServiceCollection();
        services.AddActivitiesDesignEntityFrameworkCore(new() { Provider = "Sqlite", ConnectionString = ConnectionString });
        services.AddEfModuleMigrations<ActivitiesDesignDbContext>("Sqlite");

        var registration = Assert.Single(services
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<ShellInitializerRegistration>()
            .Where(candidate => candidate.InitializerType == typeof(EfModuleMigrator<ActivitiesDesignDbContext>)));

        // CShells runs initializers by phase. Shell tasks and seeders register at Start, so a module's schema
        // must be applied in an earlier phase or they read tables that do not exist yet.
        Assert.Equal(LifecyclePhase.Prepare, registration.Phase);
        Assert.True(registration.Phase < LifecyclePhase.Start);
        Assert.Equal(0, registration.Order);
    }

    [Fact]
    public async Task A_migrator_left_behind_by_a_backend_switch_does_nothing()
    {
        var services = new ServiceCollection();
        services.AddEfModuleMigrations<ActivitiesDesignDbContext>("Sqlite");
        await using var provider = services.BuildServiceProvider();

        await provider.GetRequiredService<IShellInitializer>().InitializeAsync();
        Assert.False(File.Exists(databasePath));
    }

    public void Dispose()
    {
        if (File.Exists(databasePath))
            File.Delete(databasePath);
    }

    private static async Task InstallModulesAsync(IEnumerable<EfModuleDescriptor> modules, string connection)
    {
        foreach (var module in modules)
        {
            await using var context = ModuleContextCatalog.Create(module.RequireProviderContext("Sqlite"), connection);
            await EfDatabaseMigrator.ApplyAsync(context, EfProviderNames.Sqlite, EfMigratePolicy.AutoMigrate);
        }
    }

    private static async Task<HashSet<string>> ReadHistoryTablesAsync(string connection)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using var database = new SqliteConnection(connection);
        await database.OpenAsync();
        await using var command = database.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE '__EFMigrationsHistory_%'";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            tables.Add(reader.GetString(0));
        return tables;
    }

    private sealed class ReadsActivitiesOnInitialization(IServiceScopeFactory scopes) : IShellInitializer
    {
        public int? Count { get; private set; }

        public async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            await using var scope = scopes.CreateAsyncScope();
            Count = await scope.ServiceProvider.GetRequiredService<ActivitiesDesignDbContext>().ActivityDefinitions.CountAsync(cancellationToken);
        }
    }
}
