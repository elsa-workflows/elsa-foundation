using System.Text;
using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Configuration;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.ProviderTests;

[Collection(RuntimeBookmarksPostgreSqlFixture.CollectionName)]
public sealed class KernelExecutablePinBucketsPostgreSqlTests(RuntimeBookmarksPostgreSqlFixture fixture)
{
    [SkippableFact]
    public async Task Frozen_bucket_sweeps_resume_and_defer_late_commits_to_the_next_pass()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "PostgreSQL is unavailable.");
        Skip.IfNot(Environment.GetEnvironmentVariable("ELSA_EXPERIMENTAL_SHARDED_RETENTION") == "1",
            "The experimental pin bucket store must be enabled for this test.");
        var database = await fixture.CreateEmptyDatabaseAsync("pin_bucket_scan");
        var tenant = new PersistenceScope("kernel-pin-buckets");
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
        await db.Database.MigrateAsync();
        try
        {
            await db.Database.ExecuteSqlRawAsync(EfRuntimeKernelExecutablePinStore.BucketPrototypeSchema);
            var now = DateTimeOffset.UtcNow;
            var identity = new WorkflowExecutableIdentity("bucket-artifact", "definition", "version", "1", "hash");
            var material = new WorkflowExecutable(identity,
                new ExecutableNode("root", "authored", "test/activity", "1.0.0",
                    new RuntimeActivityDescriptor("test", "1.0.0", JsonSerializer.SerializeToElement(new { })),
                    new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
                new Dictionary<string, WorkflowExecutableResumeTarget>(), now.AddHours(-1), new Dictionary<string, string>(),
                inputContract: null, dependencies: [], incidentStrategy: IncidentStrategyBuiltIns.FaultReference);
            await seed.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(material);
            var originals = Enumerable.Range(0, 40)
                .Select(i => new RuntimeKernelExecutablePin(tenant, tenant.Value, $"actor-{i}", identity, $"issued-{i}")).ToArray();
            Assert.True(await seed.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinStore>().TryPinAsync(originals));
            var rows = await db.KernelExecutablePins.AsNoTracking().OrderBy(pin => pin.InsertionOrdinal).ToArrayAsync();
            var groups = rows.Skip(1).GroupBy(pin => pin.Id[0]).Where(group => group.Count() >= 2).Take(2)
                .Select(group => group.Take(2).ToArray()).ToArray();
            Assert.Equal(2, groups.Length);
            await db.KernelExecutablePins.Where(row => row.InsertionOrdinal > 1).ExecuteDeleteAsync();

            await PutAsync(groups.Select(group => group[0]).ToArray(), commit: true);
            await using var heldScope = app.CreateAsyncScope();
            var heldDb = heldScope.ServiceProvider.GetRequiredService<RuntimeDbContext>();
            await using var held = await heldDb.Database.BeginTransactionAsync();
            Assert.Equal(1, await Writer(heldScope).InsertBucketPinsAsync(tenant, [groups[0][1]], PinTable, default));

            await using var readerScope = app.CreateAsyncScope();
            var reader = readerScope.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinScanStore>();
            var first = Assert.IsAssignableFrom<IRuntimeKernelExecutablePinScanPage>(await reader.ReadScanPageAsync(tenant, 1));
            Assert.True(first.HasMore);
            var legacy = Assert.Single(first.Items).ActorReference;
            Assert.True(await reader.TryAdvanceScanAsync(tenant, first));

            // The other bucket makes a durable allocation while the first bucket is still locked.
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await PutAsync([groups[1][1]], commit: true, budget.Token);
            await held.CommitAsync();
            var rolledBack = rows.Skip(1).First(row => groups.All(group => group.All(pin => pin.Id != row.Id)));
            await PutAsync([rolledBack], commit: false);

            await using var restartedScope = app.CreateAsyncScope();
            var restarted = restartedScope.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinScanStore>();
            Assert.False(await restarted.TryAdvanceScanAsync(tenant, first));
            var previousPass = await CompletePassAsync(restarted);
            Assert.Equal(groups.Select(group => ActorOf(group[0])).Order(), previousPass.Order());
            var nextPass = await CompletePassAsync(restarted);
            var expected = groups.SelectMany(group => group).Select(ActorOf).Append(legacy).Order();
            Assert.Equal(expected, nextPass.Order());
            Assert.DoesNotContain(ActorOf(rolledBack), nextPass);
        }
        finally { await db.Database.EnsureDeletedAsync(); }

        async Task PutAsync(RuntimeKernelExecutablePinEntity[] rows, bool commit, CancellationToken token = default)
        {
            await using var scope = app.CreateAsyncScope();
            var writerDb = scope.ServiceProvider.GetRequiredService<RuntimeDbContext>();
            await using var transaction = await writerDb.Database.BeginTransactionAsync(token);
            Assert.Equal(rows.Length, await Writer(scope).InsertBucketPinsAsync(tenant, rows, PinTable, token));
            if (commit) await transaction.CommitAsync(token);
            else await transaction.RollbackAsync(token);
        }

        async Task<List<string>> CompletePassAsync(IRuntimeKernelExecutablePinScanStore scanner)
        {
            var seen = new List<string>();
            for (var i = 0; i < 8; i++)
            {
                var page = Assert.IsAssignableFrom<IRuntimeKernelExecutablePinScanPage>(await scanner.ReadScanPageAsync(tenant, 1));
                seen.AddRange(page.Items.Select(pin => pin.ActorReference));
                Assert.True(await scanner.TryAdvanceScanAsync(tenant, page));
                if (!page.HasMore) return seen;
            }
            throw new InvalidOperationException("The frozen sweep did not finish.");
        }
    }

    private static string ActorOf(RuntimeKernelExecutablePinEntity row)
    {
        using var content = JsonDocument.Parse(row.ContentJson ?? throw new InvalidDataException("The test pin has no content."));
        var encoded = content.RootElement.GetProperty("actorReference").GetString()!;
        return Encoding.Unicode.GetString(Convert.FromBase64String(encoded));
    }

    private const string PinTable = """ "RuntimeKernelExecutablePins" """;
    private static EfRuntimeKernelExecutablePinStore Writer(AsyncServiceScope scope) =>
        Assert.IsType<EfRuntimeKernelExecutablePinStore>(scope.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinStore>());

    private sealed class Access(PersistenceScope scope) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(scope);
    }
}
