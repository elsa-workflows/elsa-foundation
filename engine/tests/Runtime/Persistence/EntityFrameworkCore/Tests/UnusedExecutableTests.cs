using Elsa.Persistence.EntityFrameworkCore.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

public sealed class UnusedExecutableTests
{
    [Fact]
    public Task Cleanup_deletes_only_executables_that_nothing_needs() => RunAsync(UnusedExecutableContract.KeepsWhatIsNeededAsync);

    [Fact]
    public Task Cleanup_yields_to_a_publish_that_comes_in_between() => RunAsync(UnusedExecutableContract.YieldsToAPublishAsync);

    [Fact]
    public Task Cleanup_checks_again_after_it_reserved_an_executable() => RunAsync(UnusedExecutableContract.ChecksAgainAfterReservingAsync);

    [Fact]
    public Task Cleanup_goes_on_after_an_executable_that_cannot_be_deleted() => RunAsync(UnusedExecutableContract.GoesOnAfterAFailureAsync);

    [Fact]
    public Task Cleanup_yields_to_a_retry_of_a_failed_delivery() => RunAsync(UnusedExecutableContract.YieldsToARetryAsync);

    [Fact]
    public Task Cleanup_and_publishing_can_run_at_once() => RunAsync(UnusedExecutableContract.PublishAndCleanupAtOnceAsync);

    [Fact]
    public Task Cleanup_deletes_old_deliveries_and_event_receipts() => RunAsync(UnusedExecutableContract.DeletesOldDeliveriesAsync);

    private static async Task RunAsync(Func<Func<IInterceptor[], RuntimeDbContext>, Task> check)
    {
        await using var database = new TemporarySqliteDatabase("unused-executables");
        RuntimeSqliteDbContext Open(params IInterceptor[] interceptors) => new(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(database.ConnectionString).AddInterceptors(interceptors).Options);
        await using (var context = Open()) await context.Database.MigrateAsync();
        await check(Open);
    }
}
