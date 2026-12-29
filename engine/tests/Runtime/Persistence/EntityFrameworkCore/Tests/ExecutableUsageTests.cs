using System.Text.Json;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Persistence.EntityFrameworkCore.Tests;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

/// <summary>What the store keeps so that unused executables can be found: which executable runs which, and when each was last saved.</summary>
public sealed class ExecutableUsageTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private readonly TemporarySqliteDatabase _database = new("executable-usage");
    private readonly FakeTimeProvider _clock = new(Now);

    public async Task InitializeAsync()
    {
        await using var context = Open();
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task A_parent_keeps_one_row_for_each_child_and_takes_them_along_when_it_is_deleted()
    {
        await using var context = Open();
        var store = Store(context);
        var (first, second) = (Executable("first"), Executable("second"));
        // One child is saved with the parent, the other one before it.
        await store.SaveAsync(first);
        await store.SaveBatchAsync([second, Executable("parent", first, second)]);
        await store.SaveAsync(Executable("other-parent", first));

        Assert.Equal([("other-parent", "first"), ("parent", "first"), ("parent", "second")], await DependenciesAsync(context));
        Assert.Equal(["other-parent", "parent"], (await store.ListCallersAsync("first")).Order());
        Assert.True(await store.DeleteAsync("parent"));
        Assert.Equal([("other-parent", "first")], await DependenciesAsync(context));
        Assert.Equal(["other-parent"], await store.ListCallersAsync("first"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saving_an_executable_again_or_a_new_parent_of_it_counts_as_a_save_and_takes_a_deletion_back(bool parent)
    {
        await using var context = Open();
        await using var other = Open();
        var store = Store(context);
        var executable = Executable("child");
        await store.SaveAsync(executable);
        Assert.Equal(Now.UtcTicks, await SavedAtAsync(context, "child"));
        _clock.Advance(TimeSpan.FromHours(1));
        var now = _clock.GetUtcNow();
        var guard = Assert.IsType<WorkflowExecutableDeletionGuard>(await store.TryBeginDeletionAsync("child", "cleanup", now.AddMinutes(1), now));

        await Store(other).SaveAsync(parent ? Executable("parent", executable) : executable);

        Assert.Equal(now.UtcTicks, await SavedAtAsync(context, "child"));
        Assert.False(await store.DeleteAsync(guard, now));
        Assert.NotNull(await store.TryAcquireRootWriteLeaseAsync("child", "publish", now.AddMinutes(1), now));
    }

    [Fact]
    public async Task A_batch_takes_a_deletion_back_also_when_another_host_saves_the_next_executable_meanwhile()
    {
        var (guarded, next) = (Executable("guarded"), Executable("next"));
        await using var other = Open();
        await Store(other).SaveAsync(guarded);
        var guard = Assert.IsType<WorkflowExecutableDeletionGuard>(
            await Store(other).TryBeginDeletionAsync("guarded", "cleanup", Now.AddMinutes(1), Now));
        // Between the two reads of the second executable.
        var meanwhile = new BeforeTableRead(RuntimeArtifactEfModule.WorkflowExecutableCoordinationTableName,
            () => Store(other).SaveAsync(next).AsTask(), skippedReads: 1);
        await using var context = Open(meanwhile);

        await Store(context).SaveBatchAsync([guarded, next]);

        Assert.Equal(1, meanwhile.Callbacks);
        Assert.False(await Store(other).DeleteAsync(guard, Now));
    }

    [Fact]
    public async Task Saves_shortly_after_each_other_do_not_change_the_row_again()
    {
        await using var context = Open();
        var store = Store(context);
        var child = Executable("child");
        await store.SaveAsync(child);
        _clock.Advance(TimeSpan.FromSeconds(30));

        await store.SaveAsync(child);
        await store.SaveAsync(Executable("parent", child));

        Assert.Equal(Now.UtcTicks, await SavedAtAsync(context, "child"));
        Assert.All(await context.WorkflowExecutableCoordinations.AsNoTracking().Select(row => row.Revision).ToArrayAsync(), revision => Assert.Equal(1, revision));
    }

    private RuntimeSqliteDbContext Open(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(_database.ConnectionString).AddInterceptors(interceptors).Options);

    private EfWorkflowExecutableStore Store(RuntimeDbContext context) => new(context, new ScopedAccess(), _clock);

    private static async Task<(string Parent, string Child)[]> DependenciesAsync(RuntimeDbContext context)
    {
        var names = new[] { "first", "second", "parent", "other-parent" }.ToDictionary(Hash);
        var rows = await context.WorkflowExecutableDependencies.AsNoTracking().ToArrayAsync();
        return rows.Select(row => (names[row.ParentArtifactIdHash], names[row.ChildArtifactIdHash])).Order().ToArray();
    }

    private static Task<long> SavedAtAsync(RuntimeDbContext context, string id)
    {
        var hash = Hash(id);
        return context.WorkflowExecutableCoordinations.AsNoTracking().Where(row => row.ArtifactIdHash == hash).Select(row => row.SavedAtUtcTicks).SingleAsync();
    }

    private static WorkflowExecutable Executable(string id, params WorkflowExecutable[] children) =>
        new(new(id, "definition-" + id, "version-" + id, "1", "hash-" + id),
            new ExecutableNode("root", "authored", "test/activity", "1.0.0",
                new RuntimeActivityDescriptor("test", "1.0.0", JsonSerializer.SerializeToElement(new { })),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
            Now, new Dictionary<string, string>(),
            inputContract: null, dependencies: children.Select(child =>
                new WorkflowExecutableDependency(child.Identity.ArtifactId, child.Identity.ArtifactHash, ["root"])).ToArray(),
            incidentStrategy: IncidentStrategyBuiltIns.FaultReference);

    private sealed class ScopedAccess : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(new("scope"));
    }
}
