using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.ProviderTests;

/// <summary>
/// Runs <see cref="WorkflowActivationCrashContract"/> on PostgreSQL, including the switches and discards that
/// another writer interleaves inside their serializable transactions (#2230).
/// </summary>
[Collection(RuntimeBookmarksPostgreSqlFixture.CollectionName)]
public sealed class RuntimeWorkflowActivationCrashPostgreSqlTests(RuntimeWorkflowActivationCrashPostgreSqlTests.Database database)
    : IClassFixture<RuntimeWorkflowActivationCrashPostgreSqlTests.Database>
{
    public static TheoryData<string> Scenarios => WorkflowActivationCrashContract.Scenarios;

    public static TheoryData<string> ConcurrentSwitchScenarios => WorkflowActivationCrashContract.ConcurrentSwitchScenarios;

    [SkippableTheory]
    [MemberData(nameof(Scenarios))]
    public Task PostgreSql(string scenario) => database.RunAsync(scenario);

    [SkippableTheory]
    [MemberData(nameof(ConcurrentSwitchScenarios))]
    public Task PostgreSql_concurrent_switches(string scenario) => database.RunConcurrentAsync(scenario);

    public sealed class Database(RuntimeBookmarksPostgreSqlFixture server) : ActivationCrashDatabase(server)
    {
        protected override RuntimeDbContext Open(string connection, IInterceptor[] interceptors) =>
            new RuntimePostgreSqlDbContext(new DbContextOptionsBuilder<RuntimePostgreSqlDbContext>().UseNpgsql(connection).AddInterceptors(interceptors).Options);
    }
}

/// <summary>Runs <see cref="WorkflowActivationCrashContract"/> on SQL Server.</summary>
[Collection(RuntimeBookmarksSqlServerFixture.CollectionName)]
public sealed class RuntimeWorkflowActivationCrashSqlServerTests(RuntimeWorkflowActivationCrashSqlServerTests.Database database)
    : IClassFixture<RuntimeWorkflowActivationCrashSqlServerTests.Database>
{
    public static TheoryData<string> Scenarios => WorkflowActivationCrashContract.Scenarios;

    [SkippableTheory]
    [MemberData(nameof(Scenarios))]
    public Task SqlServer(string scenario) => database.RunAsync(scenario);

    public sealed class Database(RuntimeBookmarksSqlServerFixture server) : ActivationCrashDatabase(server)
    {
        protected override RuntimeDbContext Open(string connection, IInterceptor[] interceptors) =>
            new RuntimeSqlServerDbContext(new DbContextOptionsBuilder<RuntimeSqlServerDbContext>().UseSqlServer(connection).AddInterceptors(interceptors).Options);
    }
}

/// <summary>Runs <see cref="WorkflowActivationCrashContract"/> on MySQL.</summary>
[Collection(RuntimeBookmarksMySqlFixture.CollectionName)]
public sealed class RuntimeWorkflowActivationCrashMySqlTests(RuntimeWorkflowActivationCrashMySqlTests.Database database)
    : IClassFixture<RuntimeWorkflowActivationCrashMySqlTests.Database>
{
    public static TheoryData<string> Scenarios => WorkflowActivationCrashContract.Scenarios;

    [SkippableTheory]
    [MemberData(nameof(Scenarios))]
    public Task MySql(string scenario) => database.RunAsync(scenario);

    public sealed class Database(RuntimeBookmarksMySqlFixture server) : ActivationCrashDatabase(server)
    {
        protected override RuntimeDbContext Open(string connection, IInterceptor[] interceptors) =>
            new RuntimeMySqlDbContext(new DbContextOptionsBuilder<RuntimeMySqlDbContext>().UseMySQL(connection).AddInterceptors(interceptors).Options);
    }
}

/// <summary>
/// One migrated database for a class's scenarios, dropped after them; each scenario runs in a persistence scope of its
/// own. The server's shared database will not do: its other tests create their schema both with and without migrations,
/// and whichever comes first shuts the other out.
/// </summary>
public abstract class ActivationCrashDatabase(RuntimeBookmarksProviderFixture server) : IAsyncLifetime
{
    private string? _connection;

    protected abstract RuntimeDbContext Open(string connection, IInterceptor[] interceptors);

    public async Task InitializeAsync()
    {
        if (!server.IsAvailable) return;
        _connection = await server.CreateEmptyDatabaseAsync("activation_crash");
        await using var context = Open(_connection, []);
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_connection is null) return;
        await using var context = Open(_connection, []);
        await context.Database.EnsureDeletedAsync();
    }

    public Task RunAsync(string scenario)
    {
        var (connection, scope) = (Connection(), $"activation-crash-{Guid.NewGuid():N}");
        return WorkflowActivationCrashContract.RunAsync(scenario, () => ActivationStores.EntityFramework(Open(connection, []), scope));
    }

    public Task RunConcurrentAsync(string scenario)
    {
        var (connection, scope) = (Connection(), $"activation-concurrent-{Guid.NewGuid():N}");
        return WorkflowActivationCrashContract.RunConcurrentAsync(scenario, interceptors => ActivationStores.EntityFramework(Open(connection, interceptors), scope));
    }

    private string Connection()
    {
        Skip.IfNot(server.IsAvailable, server.SkipReason ?? "The native provider is unavailable.");
        return _connection!;
    }
}
