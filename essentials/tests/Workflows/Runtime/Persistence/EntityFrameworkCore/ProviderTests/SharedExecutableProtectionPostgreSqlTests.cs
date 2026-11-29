using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Core.Configuration;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.ProviderTests;

[Collection(RuntimeBookmarksPostgreSqlFixture.CollectionName)]
public sealed class SharedExecutableProtectionPostgreSqlTests(RuntimeBookmarksPostgreSqlFixture fixture)
{
    [SkippableFact]
    public async Task Shared_closure_protection_allows_other_readers_and_excludes_deletion_of_a_transitive_dependency()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "PostgreSQL is unavailable.");
        var database = await fixture.CreateEmptyDatabaseAsync("shared_executable_protection");
        var tenant = new PersistenceScope("shared-protection");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<IPersistenceAccessContextAccessor>(new Access(tenant));
        WorkflowPublicationDefaults.Add(services);
        new RuntimeArtifactsEntityFrameworkCoreFeature
        {
            Provider = "PostgreSql", ConnectionString = database, CacheWorkflowExecutables = true,
            RecoveryContinuationSigningKey = new string('r', 64)
        }.ConfigureServices(services);

        await using var app = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var seed = app.CreateAsyncScope();
        var db = seed.ServiceProvider.GetRequiredService<RuntimeDbContext>();
        var store = seed.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>();
        await db.Database.MigrateAsync();
        try
        {
            var leaf = Artifact("leaf");
            var child = Artifact("child", leaf);
            var root = Artifact("root", child);
            foreach (var item in new[] { leaf, child, root }) await store.SaveAsync(item);
            var encodedLeaf = EfRelationalIdentity.Encode(leaf.Identity.ArtifactId);
            var leafCoordinationId = await db.WorkflowExecutableCoordinations.Where(row => row.ArtifactId == encodedLeaf)
                .Select(row => row.Id).SingleAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;

            await using (var first = app.CreateAsyncScope())
            await using (var second = app.CreateAsyncScope())
            await using (var exclusive = app.CreateAsyncScope())
            {
                var firstDb = first.ServiceProvider.GetRequiredService<RuntimeDbContext>();
                var secondDb = second.ServiceProvider.GetRequiredService<RuntimeDbContext>();
                var exclusiveDb = exclusive.ServiceProvider.GetRequiredService<RuntimeDbContext>();
                await using var firstTransaction = await firstDb.Database.BeginTransactionAsync(token);
                await using var secondTransaction = await secondDb.Database.BeginTransactionAsync(token);
                await using var exclusiveTransaction = await exclusiveDb.Database.BeginTransactionAsync(token);
                Assert.True(await Store(first).TryShareLockRootClosureAsync([root.Identity], token));
                Assert.True(await Store(second).TryShareLockRootClosureAsync([child.Identity, root.Identity], token));

                await exclusiveDb.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '250ms'", token);
                var blocked = await Record.ExceptionAsync(() =>
                    PostgresAdmissionRowLock.ReadAsync<WorkflowExecutableCoordinationEntity>(exclusiveDb,
                        leafCoordinationId, token, forUpdate: true));
                Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(blocked?.GetBaseException()).SqlState);
            }

            var now = DateTimeOffset.UtcNow;
            var guard = Assert.IsType<WorkflowExecutableDeletionGuard>(await store.TryBeginDeletionAsync(
                leaf.Identity.ArtifactId, "leaf-collection", now.AddMinutes(1), now, token));
            await using (var attempt = app.CreateAsyncScope())
            {
                var attemptDb = attempt.ServiceProvider.GetRequiredService<RuntimeDbContext>();
                await using var transaction = await attemptDb.Database.BeginTransactionAsync(token);
                Assert.False(await Store(attempt).TryShareLockRootClosureAsync([root.Identity], token));
            }

            Assert.True(await store.CancelDeletionAsync(guard, token));
            await using (var attempt = app.CreateAsyncScope())
            {
                var attemptDb = attempt.ServiceProvider.GetRequiredService<RuntimeDbContext>();
                await using var transaction = await attemptDb.Database.BeginTransactionAsync(token);
                Assert.False(await Store(attempt).TryShareLockRootClosureAsync(
                    [root.Identity with { ArtifactHash = "wrong-root-hash" }], token));
            }
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private static EfWorkflowExecutableStore Store(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<EfWorkflowExecutableStore>();

    private static WorkflowExecutable Artifact(string name, params WorkflowExecutable[] dependencies) => new(
        new WorkflowExecutableIdentity(name, "definition-" + name, "version-" + name, "1", "hash-" + name),
        new ExecutableNode("root", "authored", "test/activity", "1.0.0",
            new RuntimeActivityDescriptor("test", "1.0.0", JsonSerializer.SerializeToElement(new { })),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
        new Dictionary<string, WorkflowExecutableResumeTarget>(), DateTimeOffset.UtcNow,
        new Dictionary<string, string>(), inputContract: null,
        dependencies: dependencies.Select(item => new WorkflowExecutableDependency(
            item.Identity.ArtifactId, item.Identity.ArtifactHash, ["root"])).ToArray(),
        incidentStrategy: IncidentStrategyBuiltIns.FaultReference);

    private sealed class Access(PersistenceScope scope) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(scope);
    }
}
