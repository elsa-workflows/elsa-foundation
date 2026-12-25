using System.Data.Common;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Core.Configuration;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

internal static class KernelExecutablePinContract
{
    private sealed class PinCommands : DbCommandInterceptor
    {
        public bool Capture { get; set; }
        public int BusyPinReads { get; set; }
        public List<string> Pages { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData data,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Replace("\"", "").Contains("FROM elsa_runtime_kernel_executable_pin AS", StringComparison.Ordinal))
            {
                if (BusyPinReads > 0)
                {
                    BusyPinReads--;
                    throw new SqliteException("Test pin read encountered SQLITE_BUSY.", 5);
                }
                if (Capture) Pages.Add(command.CommandText);
            }
            return ValueTask.FromResult(result);
        }
    }

    internal static async Task RunAsync(string provider, string connectionString, string scope = "kernel-pin-tenant")
    {
        var now = new DateTimeOffset(2026, 11, 27, 1, 0, 0, TimeSpan.Zero);
        var tenant = new PersistenceScope(scope);
        var clock = new FakeTimeProvider(now);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IPersistenceAccessContextAccessor>(new Access(tenant));
        WorkflowPublicationDefaults.Add(services);
        new RuntimeArtifactsEntityFrameworkCoreFeature
        {
            Provider = provider, ConnectionString = connectionString, CacheWorkflowExecutables = true,
            RecoveryContinuationSigningKey = new string('r', 64)
        }.ConfigureServices(services);
        var queries = new PinCommands();
        if (provider == "Sqlite")
            services.ConfigureDbContext<RuntimeSqliteDbContext>(options => options.AddInterceptors(queries));
        else
            services.ConfigureDbContext<RuntimePostgreSqlDbContext>(options => options.AddInterceptors(queries));
        await using var app = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var writerScope = app.CreateAsyncScope();
        var db = writerScope.ServiceProvider.GetRequiredService<RuntimeDbContext>();
        await db.Database.MigrateAsync();
        var material = writerScope.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>();
        var pins = writerScope.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinStore>();

        var dependency = Artifact("dependency");
        var selected = Artifact("selected", new WorkflowExecutableDependency(dependency.Identity.ArtifactId, dependency.Identity.ArtifactHash, ["root"]));
        var orphan = Artifact("orphan");
        foreach (var artifact in new[] { selected, dependency, orphan }) await material.SaveAsync(artifact);
        var first = new RuntimeKernelExecutablePin(tenant, tenant.Value, "actor-one", selected.Identity, "issued-one");
        var second = first with { ActorReference = "actor-two", Issuance = "issued-two" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => pins.TryPinAsync([first with { Tenant = "other-tenant" }]).AsTask());
        if (provider == "Sqlite")
        {
            queries.BusyPinReads = EfWriteRetry.DefaultMaxAttempts;
            var exhausted = await Assert.ThrowsAsync<TimeoutException>(() => pins.TryPinAsync([first]).AsTask());
            Assert.Equal(5, Assert.IsType<SqliteException>(exhausted.InnerException).SqliteErrorCode);
            Assert.Equal(0, queries.BusyPinReads);
            Assert.Empty(await pins.ListPinnedExecutableArtifactIdsAsync());
        }

        await Assert.ThrowsAsync<WorkflowExecutableDependencyGraphException>(() =>
            pins.TryPinAsync([first, second with { Executable = selected.Identity with { ArtifactHash = "different-hash" } }]).AsTask());
        Assert.Empty(await pins.ListPinnedExecutableArtifactIdsAsync());

        var guard = Assert.IsType<WorkflowExecutableDeletionGuard>(await material.TryBeginDeletionAsync(dependency.Identity.ArtifactId,
            "deleting-dependency", now.AddMinutes(1), now));
        await Assert.ThrowsAsync<WorkflowExecutableRootWriteLeaseUnavailableException>(() => pins.TryPinAsync([first, second]).AsTask());
        Assert.Empty(await pins.ListPinnedExecutableArtifactIdsAsync());
        await material.CancelDeletionAsync(guard);

        await using var peerScope = app.CreateAsyncScope();
        var peer = peerScope.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinStore>();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var contender = Task.Run(async () =>
        {
            await start.Task;
            return await peer.TryPinAsync([first, second]);
        });
        start.SetResult();
        Assert.All(await Task.WhenAll(contender, pins.TryPinAsync([first, second]).AsTask()), result => Assert.True(result));
        Assert.Equal(2, await db.KernelExecutablePins.CountAsync());
        await Assert.ThrowsAsync<InvalidDataException>(() => pins.TryPinAsync([first with { Issuance = "another-issuance" }]).AsTask());
        await Assert.ThrowsAsync<InvalidDataException>(() => pins.TryPinAsync([first with { Executable = orphan.Identity }]).AsTask());

        await using var reopened = app.CreateAsyncScope();
        var roots = reopened.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinStore>();
        Assert.Equal([selected.Identity.ArtifactId], await roots.ListPinnedExecutableArtifactIdsAsync());
        var tail = Assert.IsType<string>(await roots.ReadOpenTailAsync(tenant));
        var left = await roots.ListOpenAsync(tenant, null, tail, 1);
        var right = await roots.ListOpenAsync(tenant, Assert.IsType<string>(left.Next), tail, 1);
        Assert.Null(right.Next);
        Assert.Equal(new[] { first, second }, left.Items.Concat(right.Items).OrderBy(pin => pin.ActorReference, StringComparer.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => roots.ReadOpenTailAsync(new("other-scope")).AsTask());
        Assert.Equal([selected.Identity.ArtifactId], await material.ListMaterialRetentionRootIdsAsync());
        Assert.NotNull(await material.FindAsync(selected.Identity.ArtifactId));
        Assert.NotNull(await material.FindAsync(dependency.Identity.ArtifactId));

        await db.KernelExecutablePins.ExecuteUpdateAsync(rows => rows.SetProperty(row => row.ScopeKeyHash, new string('A', 64)));
        await Assert.ThrowsAsync<InvalidDataException>(() => roots.ListPinnedExecutableArtifactIdsAsync().AsTask());
        var exactScopeHash = EfRuntimeOperationalStoreSupport.Hash(tenant.Value);
        await db.KernelExecutablePins.ExecuteUpdateAsync(rows => rows.SetProperty(row => row.ScopeKeyHash, exactScopeHash));

        Assert.False(await roots.TryReleaseAsync(first, (_, _) => ValueTask.FromResult(RuntimeKernelExecutablePinProof.Unresolved)));
        Assert.False(await roots.TryReleaseAsync(first, (_, _) => throw new TimeoutException()));
        Assert.False(await roots.TryReleaseAsync(first, (_, _) => ValueTask.FromResult((RuntimeKernelExecutablePinProof)40)));
        await Assert.ThrowsAsync<InvalidDataException>(() => roots.TryReleaseAsync(first with { Issuance = "invalid" }, UnexpectedProof).AsTask());
        Assert.Equal([selected.Identity.ArtifactId], await material.ListMaterialRetentionRootIdsAsync());

        Assert.True(await roots.TryReleaseAsync(first, (observed, _) =>
        {
            Assert.Equal(first, observed);
            return ValueTask.FromResult(RuntimeKernelExecutablePinProof.BirthRetired);
        }));
        Assert.False(await roots.TryReleaseAsync(first, UnexpectedProof));
        Assert.Equal(1, await db.KernelExecutablePins.CountAsync());
        Assert.Equal([selected.Identity.ArtifactId], await material.ListMaterialRetentionRootIdsAsync());
        Assert.True(await roots.TryReleaseAsync(second, (observed, _) =>
        {
            Assert.Equal(second, observed);
            return ValueTask.FromResult(RuntimeKernelExecutablePinProof.IssuanceFencedAbsent);
        }));
        Assert.Empty(await roots.ListPinnedExecutableArtifactIdsAsync());
        Assert.Null(await roots.ReadOpenTailAsync(tenant));
        Assert.Equal(0, await db.KernelExecutablePins.CountAsync());
        Assert.Empty(await material.ListMaterialRetentionRootIdsAsync());

        await RefuseReplacementAsync(Artifact("replacement-root"), dependencyToReplace: null);
        var racedDependency = Artifact("replacement-dependency");
        var dependent = Artifact("replacement-parent",
            new WorkflowExecutableDependency(racedDependency.Identity.ArtifactId, racedDependency.Identity.ArtifactHash, ["root"]));
        await RefuseReplacementAsync(dependent, racedDependency);
        await CheckFiniteScanAsync();

        async Task CheckFiniteScanAsync()
        {
            var artifact = Artifact("ordered-scan-material");
            await material.SaveAsync(artifact);
            var scan = writerScope.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinScanStore>();

            // A pin that the previous version released has no content. It must not stay behind as an open one.
            Assert.True(await pins.TryPinAsync([Pin("released")]));
            var migrations = db.Database.GetMigrations().ToArray();
            var migration = Array.FindIndex(migrations, name => name.EndsWith("_DeleteReleasedExecutablePins", StringComparison.Ordinal));
            await db.GetService<IMigrator>().MigrateAsync(migrations[migration - 1]);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "RuntimeKernelExecutablePins" ("Id", "ScopeKey", "ScopeKeyHash", "Fingerprint", "SchemaVersion", "Revision", "ReleasedAtUtcTicks", "InsertionOrdinal")
                VALUES ('id', 'scope', 'hash', 'fingerprint', '1.0.0', 2, 1, 1)
                """);
            await db.Database.MigrateAsync();
            Assert.Null(await scan.ReadScanPageAsync(tenant, 1));

            var early = new[] { Pin("one"), Pin("two"), Pin("three"), Pin("four") };
            foreach (var pin in early) Assert.True(await pins.TryPinAsync([pin]));
            var peerScan = peerScope.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinScanStore>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => scan.ReadScanPageAsync(new("other-scope"), 1).AsTask());
            var firstPage = (await scan.ReadScanPageAsync(tenant, 1))!;
            var stale = (await peerScan.ReadScanPageAsync(tenant, 1))!;
            var failed = Assert.Single(firstPage.Items);
            Assert.Equal(early[0], failed);
            Assert.True(firstPage.HasMore);
            Assert.Equal(failed, Assert.Single(stale.Items));
            Assert.False(await pins.TryReleaseAsync(failed, (_, _) => throw new TimeoutException()));

            var late = new[] { Pin("late-one"), Pin("late-two"), Pin("late-three") };
            Assert.True(await peer.TryPinAsync(late));
            Assert.True(await scan.TryAdvanceScanAsync(tenant, firstPage));
            Assert.False(await peerScan.TryAdvanceScanAsync(tenant, stale));

            await using var restarted = app.CreateAsyncScope();
            var resumed = restarted.ServiceProvider.GetRequiredService<IRuntimeKernelExecutablePinScanStore>();
            queries.Capture = true;
            var page = (await resumed.ReadScanPageAsync(tenant, 2))!;
            queries.Capture = false;
            var query = Assert.Single(queries.Pages);
            Assert.Contains("\"InsertionOrdinal\" >", query);
            Assert.Matches("""ORDER BY "?\w+"?\."InsertionOrdinal" """, query.ReplaceLineEndings(" "));
            Assert.Equal(early[1..3], page.Items);
            Assert.True(page.HasMore);
            foreach (var member in early[1..])
            {
                page = (await resumed.ReadScanPageAsync(tenant, 1))!;
                Assert.Equal(member, Assert.Single(page.Items));
                Assert.True(await resumed.TryAdvanceScanAsync(tenant, page));
            }
            Assert.Equal(failed, Assert.Single((await resumed.ReadScanPageAsync(tenant, 1))!.Items));

            RuntimeKernelExecutablePin Pin(string name) => new(tenant, tenant.Value, name, artifact.Identity, "issuance-" + name);
        }

        async Task RefuseReplacementAsync(WorkflowExecutable root, WorkflowExecutable? dependencyToReplace)
        {
            var old = dependencyToReplace ?? root;
            var replacement = Material(old.Identity with { ArtifactHash = old.Identity.ArtifactHash + "-new" }, []);
            if (dependencyToReplace is not null) await material.SaveAsync(dependencyToReplace);
            await material.SaveAsync(root);
            await using var replacingScope = app.CreateAsyncScope();
            var replacing = replacingScope.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>();
            var hook = new BeforeLeaseStore(material, old.Identity.ArtifactId, async token =>
            {
                var deletion = Assert.IsType<WorkflowExecutableDeletionGuard>(await replacing.TryBeginDeletionAsync(old.Identity.ArtifactId,
                    "replace-before-lease", now.AddMinutes(1), now, token));
                Assert.True(await replacing.DeleteAsync(deletion, now, token));
                await replacing.SaveAsync(replacement, token);
            });
            var manager = new WorkflowExecutableRootWriteLeaseManager(hook, Options.Create(new WorkflowExecutableGarbageCollectionOptions()), clock);
            var racedPins = new EfRuntimeKernelExecutablePinStore(db, new Access(tenant), material, manager, clock);
            var pin = new RuntimeKernelExecutablePin(tenant, tenant.Value, root.Identity.ArtifactId, root.Identity, "race-issuance");
            await Assert.ThrowsAsync<WorkflowExecutableDependencyGraphException>(() => racedPins.TryPinAsync([pin]).AsTask());
            Assert.Equal(replacement.Identity, (await replacing.FindMaterialAsync(old.Identity.ArtifactId))?.Identity);
            Assert.Empty(await racedPins.ListPinnedExecutableArtifactIdsAsync());
        }

        static ValueTask<RuntimeKernelExecutablePinProof> UnexpectedProof(RuntimeKernelExecutablePin _, CancellationToken __) =>
            throw new InvalidOperationException("The store must not ask for a proof of this pin.");

        WorkflowExecutable Artifact(string id, params WorkflowExecutableDependency[] dependencies) =>
            Material(new(id, "definition-" + id, "version-" + id, "1", "hash-" + id), dependencies);

        WorkflowExecutable Material(WorkflowExecutableIdentity identity, WorkflowExecutableDependency[] dependencies) => new(identity,
            new ExecutableNode("root", "authored", "test/activity", "1.0.0",
                new RuntimeActivityDescriptor("test", "1.0.0", JsonSerializer.SerializeToElement(new { })),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
            new Dictionary<string, WorkflowExecutableResumeTarget>(), now.AddHours(-1), new Dictionary<string, string>(),
            inputContract: null, dependencies: dependencies, incidentStrategy: IncidentStrategyBuiltIns.FaultReference);
    }

    private sealed class BeforeLeaseStore(IWorkflowExecutableStore inner, string target, Func<CancellationToken, Task> beforeLease)
        : WorkflowExecutableStoreDecorator(inner), IWorkflowExecutableStore
    {
        private int _ran;

        bool IWorkflowExecutableStore.SupportsModelMaterial => Inner.SupportsModelMaterial;
        ValueTask<RuntimeStorePage<RuntimeExecutionMaterial>> IWorkflowExecutableStore.ListMaterialPageAsync(
            RuntimeStorePageRequest request, CancellationToken cancellationToken) => Inner.ListMaterialPageAsync(request, cancellationToken);

        public override async ValueTask<WorkflowExecutableRootWriteLease?> TryAcquireRootWriteLeaseAsync(string artifactId,
            string leaseId, DateTimeOffset expiresAt, DateTimeOffset now, CancellationToken cancellationToken = default)
        {
            if (artifactId == target && Interlocked.Exchange(ref _ran, 1) == 0)
                await beforeLease(cancellationToken);
            return await base.TryAcquireRootWriteLeaseAsync(artifactId, leaseId, expiresAt, now, cancellationToken);
        }
    }

    private sealed class Access(PersistenceScope scope) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(scope);
    }
}
