using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.ProviderTests;

/// <summary>Runs <see cref="UnusedExecutableContract"/> on one provider. Each check gets its own persistence scope.</summary>
public abstract class UnusedExecutableProviderTests(RuntimeBookmarksProviderFixture fixture)
{
    [SkippableFact]
    public Task Cleanup_deletes_only_executables_that_nothing_needs() => RunAsync(UnusedExecutableContract.KeepsWhatIsNeededAsync);

    [SkippableFact]
    public Task Cleanup_yields_to_a_publish_that_comes_in_between() => RunAsync(UnusedExecutableContract.YieldsToAPublishAsync);

    [SkippableFact]
    public Task Cleanup_checks_again_after_it_reserved_an_executable() => RunAsync(UnusedExecutableContract.ChecksAgainAfterReservingAsync);

    [SkippableFact]
    public Task Cleanup_goes_on_after_an_executable_that_cannot_be_deleted() => RunAsync(UnusedExecutableContract.GoesOnAfterAFailureAsync);

    [SkippableFact]
    public Task Cleanup_and_publishing_can_run_at_once() => RunAsync(UnusedExecutableContract.PublishAndCleanupAtOnceAsync);

    [SkippableFact]
    public Task Cleanup_deletes_old_deliveries_and_event_receipts() => RunAsync(UnusedExecutableContract.DeletesOldDeliveriesAsync);

    private protected abstract RuntimeDbContext Open(params IInterceptor[] interceptors);

    private protected async Task RunAsync(Func<Func<IInterceptor[], RuntimeDbContext>, Task> check)
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "The native provider is unavailable.");
        await using (var context = Open()) await context.Database.MigrateAsync();
        await check(Open);
    }
}

[Collection(RuntimeBookmarksPostgreSqlFixture.CollectionName)]
public sealed class UnusedExecutablePostgreSqlTests(RuntimeBookmarksPostgreSqlFixture fixture) : UnusedExecutableProviderTests(fixture)
{
    private protected override RuntimeDbContext Open(params IInterceptor[] interceptors) => new RuntimePostgreSqlDbContext(
        new DbContextOptionsBuilder<RuntimePostgreSqlDbContext>().UseNpgsql(fixture.ConnectionString).AddInterceptors(interceptors).Options);

    // SQL Server and MySQL do not deliver to standalone triggers yet (#7095).
    [SkippableFact]
    public Task Cleanup_yields_to_a_retry_of_a_failed_delivery() => RunAsync(UnusedExecutableContract.YieldsToARetryAsync);
}

[Collection(RuntimeBookmarksSqlServerFixture.CollectionName)]
public sealed class UnusedExecutableSqlServerTests(RuntimeBookmarksSqlServerFixture fixture) : UnusedExecutableProviderTests(fixture)
{
    private protected override RuntimeDbContext Open(params IInterceptor[] interceptors) => new RuntimeSqlServerDbContext(
        new DbContextOptionsBuilder<RuntimeSqlServerDbContext>().UseSqlServer(fixture.ConnectionString).AddInterceptors(interceptors).Options);
}

[Collection(RuntimeBookmarksMySqlFixture.CollectionName)]
public sealed class UnusedExecutableMySqlTests(RuntimeBookmarksMySqlFixture fixture) : UnusedExecutableProviderTests(fixture)
{
    private protected override RuntimeDbContext Open(params IInterceptor[] interceptors) => new RuntimeMySqlDbContext(
        new DbContextOptionsBuilder<RuntimeMySqlDbContext>().UseMySQL(fixture.ConnectionString).AddInterceptors(interceptors).Options);
}
