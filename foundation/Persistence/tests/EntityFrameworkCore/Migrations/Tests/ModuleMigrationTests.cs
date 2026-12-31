using CShells.Features;
using CShells.Lifecycle;
using Elsa.Activities.Design.Persistence.EntityFrameworkCore;
using Elsa.Activities.Design.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests;

public sealed class ModuleMigrationTests : IDisposable
{
    private readonly string databasePath = Path.Combine(Path.GetTempPath(), $"elsa-ef-migrations-{Guid.NewGuid():N}.db");

    private string ConnectionString => $"Data Source={databasePath};Pooling=False";

    public static TheoryData<string> Providers() => [.. ModuleContextCatalog.Providers];

    /// <summary>
    /// 4.0 ships with one migration per context, <c>Initial</c>, and the schema is frozen (tools/ef/README.md). Once it has
    /// shipped a model change adds a migration, and this test has to look at the last one.
    /// </summary>
    [Theory]
    [MemberData(nameof(Providers))]
    public void Every_module_context_has_one_migration_that_describes_its_model(string provider)
    {
        const string frozen = "The schema is frozen for 4.0: tools/ef/README.md";
        var contexts = ModuleContextCatalog.Contexts(provider);
        Assert.NotEmpty(contexts);
        foreach (var type in contexts)
        {
            // Building the model never opens this placeholder connection.
            using var context = ModuleContextCatalog.Create(type, ModuleContextCatalog.PlaceholderConnection(provider));
            var migrations = context.GetService<IMigrationsAssembly>();
            Assert.True(migrations.Migrations.Count == 1 && migrations.Migrations.Keys.Single().EndsWith("_Initial", StringComparison.Ordinal),
                $"{type.Name} must have the one migration Initial, not [{string.Join(", ", migrations.Migrations.Keys)}]. {frozen}");
            Assert.False(context.Database.HasPendingModelChanges(), $"{type.Name} has model changes without a migration. {frozen}");

            // The snapshot, the migration and the model beside it can be merged separately, so each must describe the model.
            var migration = migrations.CreateMigration(migrations.Migrations.Values.Single(), context.Database.ProviderName!);
            var described = context.GetService<IModelRuntimeInitializer>().Initialize(migration.TargetModel, designTime: true);
            var model = context.GetService<IDesignTimeModel>().Model;
            var differ = context.GetService<IMigrationsModelDiffer>();
            Assert.False(differ.HasDifferences(described.GetRelationalModel(), model.GetRelationalModel()),
                $"{type.Name}: the model beside its migration differs from its own. {frozen}");
            var expected = differ.GetDifferences(null, model.GetRelationalModel());
            Assert.True(Sql(context, expected, model) == Sql(context, migration.UpOperations, described),
                $"{type.Name}: its migration does not create what its model describes. {frozen}");
        }

        // MySQL's provider repeats an AUTO_INCREMENT that the column's type already names; tools/ef/strip-provider-calls.sh
        // takes the repetition out of the migration.
        static string Sql(DbContext context, IReadOnlyList<MigrationOperation> operations, IModel model) =>
            string.Join("\n", context.GetService<IMigrationsSqlGenerator>().Generate(operations, model).Select(command => command.CommandText))
                .Replace("AUTO_INCREMENT NOT NULL AUTO_INCREMENT", "AUTO_INCREMENT NOT NULL", StringComparison.Ordinal);
    }

    /// <summary>
    /// A value-converted collection without a value comparer is compared by reference, so EF never sees an in-place
    /// change and silently skips the write; EF reports it only as warning 10620. Validate every module model and
    /// treat that warning as an error, even if another test has already built the model.
    /// </summary>
    [Theory]
    [MemberData(nameof(Providers))]
    public void Every_module_context_gives_converted_collections_a_value_comparer(string provider)
    {
        var contexts = ModuleContextCatalog.Contexts(provider);
        Assert.NotEmpty(contexts);
        foreach (var type in contexts)
        {
            using var context = ModuleContextCatalog.Create(
                type, ModuleContextCatalog.PlaceholderConnection(provider), FailOnMissingComparer);
            var failure = Record.Exception(() => ValidateComparers(context));
            Assert.True(failure is null, $"{type.Name}: {failure?.Message}");
        }
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Comparer_validation_reuses_the_provider_and_rejects_a_cached_invalid_model(string provider)
    {
        var options = new DbContextOptionsBuilder<MissingComparerContext>();
        EfRelationalProviderBinding.Use(options, provider, ModuleContextCatalog.PlaceholderConnection(provider),
            "__EFMigrationsHistory_MissingComparer");
        EfSchemaVersionMaterializationInterceptor.EnsureAdded(options);
        using var first = new MissingComparerContext(options.Options);
        var model = first.GetService<IDesignTimeModel>().Model;

        // The shared EF cache can evict either model between contexts. Give the second context
        // the first model directly so only explicit revalidation can raise the comparer warning.
        options.UseModel(model);
        FailOnMissingComparer(options);
        using var second = new MissingComparerContext(options.Options);
        Assert.Same(first.GetService<IModelSource>(), second.GetService<IModelSource>());
        Assert.Same(model, second.GetService<IDesignTimeModel>().Model);
        var failure = Assert.Throws<InvalidOperationException>(() => ValidateComparers(second));
        Assert.Contains(nameof(CoreEventId.CollectionWithoutComparer), failure.Message);
    }

    // Treat only the comparer diagnostic as a failure through EF's context-local logger. Unlike
    // ConfigureWarnings, this does not change the internal provider cache key. Disabling caching
    // still checks the global provider count, so even that path can fail before model validation.
    private static void FailOnMissingComparer(DbContextOptionsBuilder options) => options.LogTo(
        (id, _) => id == CoreEventId.CollectionWithoutComparer,
        data => throw new InvalidOperationException($"{nameof(CoreEventId.CollectionWithoutComparer)}: {data}"));

    // EF validates a model once when it is built. Revalidate the actual design-time model so the
    // comparer diagnostic is checked even when an earlier test already populated the model cache.
    private static void ValidateComparers(DbContext context) => context.GetService<IModelValidator>().Validate(
        context.GetService<IDesignTimeModel>().Model,
        context.GetService<IDiagnosticsLogger<DbLoggerCategory.Model.Validation>>());

    private sealed class MissingComparerContext(DbContextOptions<MissingComparerContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder) => builder.Entity<MissingComparerRow>()
            .Property(row => row.Values)
            .HasConversion(values => string.Join(";", values), value => value.Split(';', StringSplitOptions.None).ToList());
    }

    private sealed class MissingComparerRow
    {
        public int Id { get; set; }
        public List<string> Values { get; set; } = [];
    }

    [Fact]
    public void Every_module_derives_one_context_per_provider()
    {
        var bases = ModuleContextCatalog.AllContexts().GroupBy(type => type.BaseType!);
        Assert.All(bases, group => Assert.Equal(ModuleContextCatalog.Providers.Order(), group.Select(ModuleContextCatalog.ProviderOf).Order()));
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
