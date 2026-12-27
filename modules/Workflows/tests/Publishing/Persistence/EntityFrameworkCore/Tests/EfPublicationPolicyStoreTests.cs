using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Publishing;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Tests;

public sealed class EfPublicationPolicyStoreTests
{
    [Fact]
    public async Task Policy_round_trip_uses_collision_safe_host_and_definition_keys_and_revision_cas()
    {
        await using var database = await Database.CreateAsync();
        var host = Policy(null, "host-slot");
        await using (var context = database.Context())
        {
            var store = database.Policies(context, "tenant-a");
            var created = await store.TrySaveAsync(host, 0);
            Assert.True(created.Succeeded);
            Assert.Equal(1, created.Policy.Revision);

            var loser = await store.TrySaveAsync(host with { DefaultSlotName = "loser" }, 0);
            Assert.False(loser.Succeeded);
            Assert.Equal("host-slot", loser.Policy.DefaultSlotName);

            var definitionNamedHost = Policy("host", "definition-slot");
            Assert.True((await store.TrySaveAsync(definitionNamedHost, 0)).Succeeded);
            Assert.NotEqual(
                (await store.FindAsync(null))!.DefaultSlotName,
                (await store.FindAsync("host"))!.DefaultSlotName);
        }

        await using var restarted = database.Context();
        var loaded = await database.Policies(restarted, "tenant-a").FindAsync("host");
        Assert.Equal("definition-slot", loaded!.DefaultSlotName);
        Assert.Equal(1, loaded.Revision);
    }

    [Fact]
    public async Task Batch_policy_lookup_is_exact_and_tenant_scoped()
    {
        await using var database = await Database.CreateAsync();
        await using (var context = database.Context())
        {
            await database.Policies(context, "tenant-a").TrySaveAsync(Policy("orders", "production"), 0);
            await database.Policies(context, "tenant-a").TrySaveAsync(Policy("payments", "stable"), 0);
            await database.Policies(context, "tenant-a").TrySaveAsync(Policy(null, "host-slot"), 0);
            await database.Policies(context, "tenant-b").TrySaveAsync(Policy("orders", "foreign-production"), 0);
        }

        await using var restarted = database.Context();
        var store = database.Policies(restarted, "tenant-a");
        var policies = await store.FindByDefinitionIdsAsync(["payments", "missing", "orders", "orders"]);

        Assert.True(store.SupportsBatchDefinitionLookup);
        Assert.Equal(2, policies.Count);
        Assert.Equal("production", policies["orders"].DefaultSlotName);
        Assert.Equal("stable", policies["payments"].DefaultSlotName);
        Assert.All(policies.Values, policy => Assert.NotNull(policy.WorkflowDefinitionId));
        Assert.Empty(await database.Policies(restarted, "tenant-b").FindByDefinitionIdsAsync(["payments", "missing"]));
    }

    [Fact]
    public async Task Policy_update_race_returns_a_truthful_winner_without_corrupting_the_row()
    {
        await using var database = await Database.CreateAsync();
        await using (var setup = database.Context())
            await database.Policies(setup, "tenant-a").TrySaveAsync(Policy("cas", "first"), 0);

        await using var first = database.Context();
        await using var second = database.Context();
        var firstStore = database.Policies(first, "tenant-a");
        var secondStore = database.Policies(second, "tenant-a");
        var results = await Task.WhenAll(
            firstStore.TrySaveAsync(Policy("cas", "winner-a"), 1).AsTask(),
            secondStore.TrySaveAsync(Policy("cas", "winner-b"), 1).AsTask());

        Assert.Single(results, result => result.Succeeded);
        var winner = results.Single(result => result.Succeeded).Policy;
        Assert.Equal(2, winner.Revision);
        await using var verify = database.Context();
        var persisted = await database.Policies(verify, "tenant-a").FindAsync("cas");
        Assert.Equal(winner, persisted);
    }

    [Fact]
    public async Task Opaque_utf16_identities_are_encoded_and_round_trip()
    {
        await using var database = await Database.CreateAsync();
        const string tenant = "tenant-\0-\uD800";
        const string definition = "definition-\0-\uD801";
        const string slot = "slot-\0-\uD802";

        var policy = Policy(definition, slot);
        await using (var context = database.Context())
        {
            var policyStore = database.Policies(context, tenant);
            Assert.True((await policyStore.TrySaveAsync(policy, 0)).Succeeded);

            var storedPolicy = await context.Policies.AsNoTracking().SingleAsync();
            Assert.Equal(EfRelationalIdentity.Encode(tenant), storedPolicy.TenantId);
            Assert.Equal(EfRelationalIdentity.Encode($"workflow:{definition.Length}:{definition}"), storedPolicy.PolicyKey);
            Assert.Equal(EfRelationalIdentity.Encode(definition), storedPolicy.WorkflowDefinitionId);
            Assert.Equal(EfRelationalIdentity.Encode(slot), storedPolicy.DefaultSlotName);

            Assert.Equal(policy with { Revision = 1 }, (await policyStore.FindAsync(definition)));
        }

        await using var restarted = database.Context();
        Assert.Equal(policy with { Revision = 1 }, await database.Policies(restarted, tenant).FindAsync(definition));
    }

    [Fact]
    public async Task Hash_only_candidates_fail_closed_when_the_encoded_residual_does_not_match()
    {
        await using var database = await Database.CreateAsync();
        await using var context = database.Context();
        var policyStore = database.Policies(context, "tenant-a");
        await policyStore.TrySaveAsync(Policy("definition", "slot"), 0);
        var policyRow = await context.Policies.SingleAsync();
        policyRow.PolicyKey = EfRelationalIdentity.Encode("workflow:9:not-the-key");
        await context.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => policyStore.FindAsync("definition").AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => policyStore.FindByDefinitionIdsAsync(["definition"]).AsTask());
    }

    [Fact]
    public async Task Explicit_global_access_is_separate_from_scoped_policy_rows()
    {
        await using var database = await Database.CreateAsync();
        await using (var context = database.Context())
        {
            var globalPolicies = database.Policies(context, PersistenceAccessContext.Global);
            Assert.True((await globalPolicies.TrySaveAsync(Policy(null, "global"), 0)).Succeeded);

            Assert.NotNull(await globalPolicies.FindAsync(null));
        }

        await using (var scoped = database.Context())
        {
            Assert.Null(await database.Policies(scoped, "tenant-a").FindAsync(null));
        }
    }

    [Fact]
    public async Task A_failed_policy_write_is_not_committed_by_a_later_save_on_the_same_context()
    {
        await using var database = await Database.CreateAsync();
        await using var context = database.Context();
        var policies = database.Policies(context, "tenant-a");
        Assert.True((await policies.TrySaveAsync(Policy("zombie", "original"), 0)).Succeeded);

        // A non-concurrency failure such as a deadlock or timeout: the caller sees the write fail.
        await context.Database.ExecuteSqlRawAsync(
            $"CREATE TRIGGER reject_policy_update BEFORE UPDATE ON {PublishingPolicyEfModule.PolicyTableName} BEGIN SELECT RAISE(ABORT, 'transient'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => policies.TrySaveAsync(Policy("zombie", "failed"), 1).AsTask());
        await context.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_policy_update;");

        Assert.True((await policies.TrySaveAsync(Policy("unrelated", "slot"), 0)).Succeeded);

        await using var verify = database.Context();
        Assert.Equal("original", (await database.Policies(verify, "tenant-a").FindAsync("zombie"))!.DefaultSlotName);
    }

    [Fact]
    public async Task Policy_rows_written_by_another_module_version_report_skew_not_corruption()
    {
        await using var database = await Database.CreateAsync();
        await using (var setup = database.Context())
        {
            var store = database.Policies(setup, "tenant-a");
            Assert.True((await store.TrySaveAsync(Policy("readable", "slot"), 0)).Succeeded);
            Assert.True((await store.TrySaveAsync(Policy("drift-schema", "slot"), 0)).Succeeded);
            // A second write takes the update path, which has to stamp the column too.
            Assert.True((await store.TrySaveAsync(Policy("readable", "updated-slot"), 1)).Succeeded);
        }

        await using var context = database.Context();
        Assert.Equal([PublishingPolicyEfModule.SchemaVersion],
            await context.Policies.AsNoTracking().Select(row => row.SchemaVersion).Distinct().ToArrayAsync());
        await context.Policies
            .Where(row => row.WorkflowDefinitionId == EfRelationalIdentity.Encode("drift-schema"))
            .ExecuteUpdateAsync(row => row.SetProperty(x => x.SchemaVersion, "2.0.0"));

        await using var verify = database.Context();
        var store2 = database.Policies(verify, "tenant-a");
        // Stamping is what makes the refusal meaningful: an unmolested row still round-trips.
        Assert.Equal("updated-slot", (await store2.FindAsync("readable"))!.DefaultSlotName);
        await AssertSkewAsync(() => store2.FindAsync("drift-schema").AsTask(), "2.0.0");
    }

    [Fact]
    public void Entity_framework_replaces_the_in_memory_policy_store_and_refuses_one_the_host_added()
    {
        var options = new PublishingEntityFrameworkCoreOptions { ConnectionString = "Data Source=registration.db" };
        var composed = new ServiceCollection();
        new WorkflowsPublishingFeature().ConfigureServices(composed);
        composed.AddPublishingEntityFrameworkCore(options);

        using var provider = composed
            .AddSingleton<IPersistenceAccessContextAccessor>(new FixedAccess(PersistenceAccessContext.Global))
            .BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.IsType<EfPublicationPolicyStore>(Assert.Single(scope.ServiceProvider.GetServices<IPublicationPolicyStore>()));

        var hostProvided = new ServiceCollection();
        hostProvided.AddScoped<IPublicationPolicyStore, ForeignPolicyStore>();
        Assert.Throws<InvalidOperationException>(() => hostProvided.AddPublishingEntityFrameworkCore(options));
        Assert.Equal(typeof(ForeignPolicyStore), Assert.Single(hostProvided).ImplementationType);
    }

    private static async Task AssertSkewAsync(Func<Task> read, string found)
    {
        // A version this build does not run wrote the row. Nothing is damaged, so reporting it as
        // corruption would send an operator looking for data damage that does not exist.
        var skew = await Assert.ThrowsAsync<EfSchemaVersionSkewException>(read);
        Assert.Equal("PublishingPolicy", skew.Family);
        Assert.Equal(found, skew.Found);
        Assert.Equal(PublishingPolicyEfModule.SchemaVersion, skew.Expected);
    }

    private static PublicationPolicy Policy(string? definitionId, string slot) =>
        new(definitionId, PublicationPolicyDefaultAction.ReplaceDefaultSlot, slot, 0, new DateTimeOffset(2026, 9, 15, 12, 0, 0, TimeSpan.FromHours(2)));

    private sealed class Database : IAsyncDisposable
    {
        private readonly SqliteConnection connection;
        private Database(SqliteConnection connection) => this.connection = connection;
        public static async Task<Database> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var database = new Database(connection);
            await using var context = database.Context();
            await context.Database.EnsureCreatedAsync();
            return database;
        }
        public PublishingSnapshotReviewSqliteDbContext Context() =>
            new(new DbContextOptionsBuilder<PublishingSnapshotReviewSqliteDbContext>().UseSqlite(connection).Options);
        public EfPublicationPolicyStore Policies(PublishingSnapshotReviewDbContext context, string tenant) =>
            Policies(context, PersistenceAccessContext.Scoped(new PersistenceScope(tenant)));
        public EfPublicationPolicyStore Policies(PublishingSnapshotReviewDbContext context, PersistenceAccessContext access) =>
            new(context, new FixedAccess(access));
        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }

    private sealed class FixedAccess(PersistenceAccessContext current) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current { get; } = current;
    }

    private sealed class ForeignPolicyStore : IPublicationPolicyStore
    {
        public ValueTask<PublicationPolicy?> FindAsync(string? workflowDefinitionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<PublicationPolicyWriteResult> TrySaveAsync(PublicationPolicy policy, long expectedRevision, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
