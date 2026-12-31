using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Xunit.Sdk;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.ProviderTests;

[Collection(RuntimeBookmarksPostgreSqlFixture.CollectionName)]
public sealed class RuntimeWorkflowTriggerBindingPostgreSqlSmokeTests(RuntimeBookmarksPostgreSqlFixture fixture)
{
    [SkippableFact]
    public Task PostgreSql_trigger_binding_smoke() => RuntimeWorkflowTriggerBindingProviderSmoke.RunAsync(fixture, c => new RuntimePostgreSqlDbContext(new DbContextOptionsBuilder<RuntimePostgreSqlDbContext>().UseNpgsql(c).Options), RuntimePostgreSqlDbContext.ExpectedProviderName);
}

[Collection(RuntimeBookmarksSqlServerFixture.CollectionName)]
public sealed class RuntimeWorkflowTriggerBindingSqlServerSmokeTests(RuntimeBookmarksSqlServerFixture fixture)
{
    [SkippableFact]
    public Task SqlServer_trigger_binding_smoke() => RuntimeWorkflowTriggerBindingProviderSmoke.RunAsync(fixture, c => new RuntimeSqlServerDbContext(new DbContextOptionsBuilder<RuntimeSqlServerDbContext>().UseSqlServer(c).Options), RuntimeSqlServerDbContext.ExpectedProviderName);
}

[Collection(RuntimeBookmarksMySqlFixture.CollectionName)]
public sealed class RuntimeWorkflowTriggerBindingMySqlSmokeTests(RuntimeBookmarksMySqlFixture fixture)
{
    [SkippableFact]
    public Task MySql_trigger_binding_smoke() => RuntimeWorkflowTriggerBindingProviderSmoke.RunAsync(fixture, c => new RuntimeMySqlDbContext(new DbContextOptionsBuilder<RuntimeMySqlDbContext>().UseMySQL(c).Options), RuntimeMySqlDbContext.ExpectedProviderName);
}

internal static class RuntimeWorkflowTriggerBindingProviderSmoke
{
    public static async Task RunAsync(RuntimeBookmarksProviderFixture fixture, Func<string, RuntimeDbContext> createContext, string expectedProvider)
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "The native provider is unavailable.");
        await using var context = createContext(fixture.ConnectionString);
        Assert.Equal(expectedProvider, context.Database.ProviderName);
        await context.Database.EnsureCreatedAsync();
        var scope = $"native-{Guid.NewGuid():N}";
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor(scope));
        var binding = new WorkflowTriggerBinding(
            WorkflowTriggerBinding.BuildId("native-activation", "artifact-a", "node-a", "native-event"), "artifact-a", "definition-a", "1", "artifact-hash", "node-a", "Event", "native-event", null, new Dictionary<string, string>(), DateTimeOffset.UnixEpoch, "native-activation", "slot-a");
        var second = new WorkflowTriggerBinding(
            WorkflowTriggerBinding.BuildId("native-activation", "artifact-b", "node-b", "native-event-2"), "artifact-b", "definition-a", "1", "artifact-hash", "node-b", "Event", "native-event-2", null, new Dictionary<string, string>(), DateTimeOffset.UnixEpoch, "native-activation", "slot-a");
        await store.PrepareActivationAsync("native-activation", [binding, second]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PrepareActivationAsync("native-activation", [binding with { StimulusHash = "different" }, second]).AsTask());
        await ProjectionSteps.SwitchAsync(store, scope, "native-activation");
        var bindings = await store.ListByActivationAsync("native-activation");
        Assert.Equal(new[] { binding.TriggerBindingId, second.TriggerBindingId }.Order(StringComparer.Ordinal), bindings.Select(item => item.TriggerBindingId));
        Assert.All(bindings, item => Assert.True(item.IsActive));
    }

    private sealed class Accessor(string scope) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current { get; } = PersistenceAccessContext.Scoped(new PersistenceScope(scope));
    }
}
