using System.Data;
using System.Data.Common;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.ProviderTests;

/// <summary>The pin and the caller's own write become visible in one transaction, or neither does.</summary>
public abstract class EngineSharedPinAdmissionTests(RuntimeBookmarksProviderFixture fixture, string provider)
{
    private const string Definition = "definition-root";
    private const string SlotName = "default";
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    [SkippableFact]
    public async Task Commits_the_pin_and_the_callers_write_together_or_not_at_all()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "The native provider is unavailable.");
        var database = await fixture.CreateEmptyDatabaseAsync("engine_shared_pins");
        var tenant = new PersistenceScope("shared-pin-tenant");
        var services = new ServiceCollection();
        services.AddLogging();
        var clock = new FakeTimeProvider(Now);
        var began = new BegunTransactions();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IPersistenceAccessContextAccessor>(new Access(tenant));
        WorkflowPublicationDefaults.Add(services);
        new RuntimeArtifactsEntityFrameworkCoreFeature
        {
            Provider = provider, ConnectionString = database, CacheWorkflowExecutables = true,
            RecoveryContinuationSigningKey = new string('r', 64)
        }.ConfigureServices(services);
        Intercept(services, began);
        await using var app = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = app.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RuntimeDbContext>();
        try
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE CallerWrites (Id varchar(64) PRIMARY KEY)");
            var material = scope.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>();
            // The physical authority on the pin store's own context: the transaction locks its rows.
            var slots = new EfWorkflowActivationAuthority(db, new Access(tenant));
            var sources = scope.ServiceProvider.GetRequiredService<IWorkflowExecutableSourceReferenceStore>();
            var pins = Assert.IsType<EfRuntimeExecutablePinStore>(scope.ServiceProvider.GetRequiredService<IRuntimeExecutablePinStore>());

            var root = Artifact("root");
            await material.SaveAsync(root);
            var activated = await slots.TryActivateAsync(new(Definition, SlotName, "activation-a", WorkflowActivationSource.Publishing, 0, Now));
            Assert.True(activated.Succeeded);
            var slot = activated.Slot;
            var source = Source(root, "activation-a", slot.SlotId, tenant);
            await sources.SaveAsync(source);
            bool Matches(WorkflowActivationSlot current, WorkflowExecutableSourceReference reference) =>
                current.ActiveActivationId == "activation-a" && reference.ArtifactId == root.Identity.ArtifactId;

            // The caller refuses its own write: the pin that was about to land rolls back with it.
            Assert.False(await pins.PinLockedAndAdmitAsync([Pin("refused")], Definition, SlotName, source.SourceReferenceId, Matches,
                (transaction, token) => WriteAsync(transaction, "refused", false, token),
                null, CancellationToken.None, CancellationToken.None));
            Assert.Equal(1, _writes);
            await AssertLandedAsync(pinned: 0, written: 0);

            // The owner's last look before COMMIT says no: nothing is visible afterwards.
            Assert.False(await pins.PinLockedAndAdmitAsync([Pin("late")], Definition, SlotName, source.SourceReferenceId, Matches,
                (transaction, token) => WriteAsync(transaction, "late", true, token),
                () => false, CancellationToken.None, CancellationToken.None));
            Assert.Equal(2, _writes);
            await AssertLandedAsync(pinned: 0, written: 0);

            // The caller's write fails: the failure reaches the caller and nothing is visible.
            await Assert.ThrowsAsync<InvalidOperationException>(() => pins.PinLockedAndAdmitAsync([Pin("failed")], Definition, SlotName,
                source.SourceReferenceId, Matches, (_, _) => throw new InvalidOperationException("The caller's write failed."),
                null, CancellationToken.None, CancellationToken.None).AsTask());
            await AssertLandedAsync(pinned: 0, written: 0);

            // The collector holds a deletion guard on the root: the share lock is not enough and the lease refuses.
            var guard = Assert.IsType<WorkflowExecutableDeletionGuard>(await material.TryBeginDeletionAsync(root.Identity.ArtifactId,
                "collecting-root", Now.AddMinutes(1), Now));
            await Assert.ThrowsAsync<WorkflowExecutableRootWriteLeaseUnavailableException>(() => pins.PinLockedAndAdmitAsync([Pin("guarded")],
                Definition, SlotName, source.SourceReferenceId, Matches, (transaction, token) => WriteAsync(transaction, "guarded", true, token),
                null, CancellationToken.None, CancellationToken.None).AsTask());
            Assert.True(await material.CancelDeletionAsync(guard));
            Assert.Equal(2, _writes);
            await AssertLandedAsync(pinned: 0, written: 0);

            // The row-locked authority form: slot and source are read and share-locked inside the transaction.
            // A dependency-free root needs no lease: after the protection attempt (this slot has no protection row),
            // the one pin transaction is READ COMMITTED.
            began.Levels.Clear();
            Assert.True(await pins.PinLockedAndAdmitAsync([Pin("one")], Definition, SlotName, source.SourceReferenceId, Matches,
                (transaction, token) => WriteAsync(transaction, "one", true, token),
                () => true, CancellationToken.None, CancellationToken.None));
            Assert.Equal([IsolationLevel.ReadCommitted, IsolationLevel.ReadCommitted], began.Levels);
            await AssertLandedAsync(pinned: 1, written: 1);

            // A pin that already exists was committed with its write. The reconciliation does not write again.
            var replayed = false;
            Assert.True(await pins.PinLockedAndAdmitAsync([Pin("one")], Definition, SlotName, source.SourceReferenceId, Matches,
                (_, _) =>
            {
                replayed = true;
                return ValueTask.FromResult(true);
            }, null, CancellationToken.None, CancellationToken.None));
            Assert.False(replayed);
            await AssertLandedAsync(pinned: 1, written: 1);

            // The observed form: the caller read slot and source before, the transaction locks and compares them.
            Assert.True(await pins.PinObservedAndAdmitAsync([Pin("two"), Pin("three")], slot, source,
                (transaction, token) => WriteAsync(transaction, "two", true, token), null, CancellationToken.None, CancellationToken.None));
            await AssertLandedAsync(pinned: 3, written: 2);
            Assert.Equal(new long[] { 1, 2, 3 }, await db.EngineExecutablePins.OrderBy(pin => pin.InsertionOrdinal).Select(pin => pin.InsertionOrdinal).ToArrayAsync());

            // A root with a dependency cannot take the share-lock path. The leased SERIALIZABLE path still commits both.
            var dependency = Artifact("dependency");
            var composed = Artifact("composed", new WorkflowExecutableDependency(dependency.Identity.ArtifactId, dependency.Identity.ArtifactHash, ["root"]));
            await material.SaveAsync(dependency);
            await material.SaveAsync(composed);
            var composedSource = await PublishAsync(composed, "activation-c");
            began.Levels.Clear();
            Assert.True(await pins.PinLockedAndAdmitAsync([new(tenant, tenant.Value, "composed", composed.Identity, "issuance-composed")],
                "definition-composed", SlotName, composedSource.SourceReferenceId, (_, _) => true,
                (transaction, token) => WriteAsync(transaction, "composed", true, token), null, CancellationToken.None, CancellationToken.None));
            Assert.Equal(IsolationLevel.ReadCommitted, began.Levels[0]);
            Assert.Contains(IsolationLevel.Serializable, began.Levels);
            await AssertLandedAsync(pinned: 4, written: 3);

            // Pins of two executables cannot share one root lock. They take the leased path and refuse on the
            // publication, without an exception.
            var before = _writes;
            Assert.False(await pins.PinLockedAndAdmitAsync(
                [Pin("mixed"), new(tenant, tenant.Value, "mixed-composed", composed.Identity, "issuance-mixed-composed")],
                Definition, SlotName, source.SourceReferenceId, Matches,
                (transaction, token) => WriteAsync(transaction, "mixed", true, token), null, CancellationToken.None, CancellationToken.None));
            Assert.Equal(before, _writes);
            await AssertLandedAsync(pinned: 4, written: 3);

            // Material replaced under the same artifact id: the proof remembered for the old bytes does not admit them.
            var swapped = Artifact("swapped");
            await material.SaveAsync(swapped);
            var swappedSource = await PublishAsync(swapped, "activation-s");
            RuntimeExecutablePin Swapped(WorkflowExecutable executable) => new(tenant, tenant.Value, "swapped", executable.Identity, "issuance-swapped");
            // This call only primes the cached proof: the root validates under its share lock, then the caller refuses.
            Assert.False(await pins.PinLockedAndAdmitAsync([Swapped(swapped)], "definition-swapped", SlotName, swappedSource.SourceReferenceId,
                (_, _) => true, (transaction, token) => WriteAsync(transaction, "swapped", false, token), null, CancellationToken.None, CancellationToken.None));
            var collecting = Assert.IsType<WorkflowExecutableDeletionGuard>(await material.TryBeginDeletionAsync(swapped.Identity.ArtifactId,
                "replacing-swapped", Now.AddMinutes(1), Now));
            Assert.True(await material.DeleteAsync(collecting, Now));
            var replacement = Artifact("swapped", hash: "hash-swapped-new");
            await material.SaveAsync(replacement);
            var writes = _writes;
            await Assert.ThrowsAsync<WorkflowExecutableDependencyGraphException>(() => pins.PinLockedAndAdmitAsync([Swapped(swapped)],
                "definition-swapped", SlotName, swappedSource.SourceReferenceId, (_, _) => true,
                (transaction, token) => WriteAsync(transaction, "swapped", true, token), null, CancellationToken.None, CancellationToken.None).AsTask());
            Assert.Equal(writes, _writes);
            await AssertLandedAsync(pinned: 4, written: 3);
            Assert.True(await pins.PinLockedAndAdmitAsync([Swapped(replacement)], "definition-swapped", SlotName, swappedSource.SourceReferenceId,
                (_, _) => true, (transaction, token) => WriteAsync(transaction, "swapped", true, token), null, CancellationToken.None, CancellationToken.None));
            await AssertLandedAsync(pinned: 5, written: 4);

            // A replaced publication refuses before the caller's write is asked for.
            Assert.True((await slots.TryActivateAsync(new(Definition, SlotName, "activation-b", WorkflowActivationSource.Publishing, slot.Revision, Now))).Succeeded);
            var asked = false;
            Assert.False(await pins.PinLockedAndAdmitAsync([Pin("stale")], Definition, SlotName, source.SourceReferenceId, Matches,
                (_, _) =>
            {
                asked = true;
                return ValueTask.FromResult(true);
            }, null, CancellationToken.None, CancellationToken.None));
            Assert.False(asked);
            Assert.False(await pins.PinObservedAndAdmitAsync([Pin("stale")], slot, source, (_, _) =>
            {
                asked = true;
                return ValueTask.FromResult(true);
            }, null, CancellationToken.None, CancellationToken.None));
            Assert.False(asked);
            await AssertLandedAsync(pinned: 5, written: 4);

            // The pin of an admission that committed before the replacement still answers true, without a second write.
            Assert.True(await pins.PinLockedAndAdmitAsync([Pin("one")], Definition, SlotName, source.SourceReferenceId, Matches, (_, _) =>
            {
                asked = true;
                return ValueTask.FromResult(true);
            }, null, CancellationToken.None, CancellationToken.None));
            Assert.False(asked);

            // A source reference that expired refuses, in both forms.
            var expiring = Artifact("expiring");
            await material.SaveAsync(expiring);
            var expiringSlot = (await slots.TryActivateAsync(new("definition-expiring", SlotName, "activation-e", WorkflowActivationSource.Publishing, 0, Now))).Slot;
            var expiringSource = Source(expiring, "activation-e", expiringSlot.SlotId, tenant) with { ExpiresAt = Now.AddMinutes(1) };
            await sources.SaveAsync(expiringSource);
            clock.Advance(TimeSpan.FromMinutes(2));
            RuntimeExecutablePin[] expired = [new(tenant, tenant.Value, "expired", expiring.Identity, "issuance-expired")];
            Assert.False(await pins.PinLockedAndAdmitAsync(expired, "definition-expiring", SlotName, expiringSource.SourceReferenceId, (_, _) => true,
                (transaction, token) => WriteAsync(transaction, "expired", true, token), null, CancellationToken.None, CancellationToken.None));
            Assert.False(await pins.PinObservedAndAdmitAsync(expired, expiringSlot, expiringSource,
                (transaction, token) => WriteAsync(transaction, "expired", true, token), null, CancellationToken.None, CancellationToken.None));
            await AssertLandedAsync(pinned: 5, written: 4);

            // A publication whose protection row is open (#6350): the start locks slot, source and row, commits the
            // caller's write in one READ COMMITTED transaction, and writes no pin.
            var covered = Artifact("covered");
            await material.SaveAsync(covered);
            var coveredSource = await PublishAsync(covered, "activation-p");
            var coveredSlot = Assert.IsType<WorkflowActivationSlot>(await slots.FindAsync(covered.Identity.DefinitionId, SlotName));
            db.EngineExecutableProtections.Add(EfRuntimeExecutableProtections.Create(db, tenant.Value, covered.Identity.ArtifactId, Now.UtcTicks));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            RuntimeExecutablePin Covered(string actor) => new(tenant, tenant.Value, actor, covered.Identity, "issuance-" + actor);
            began.Levels.Clear();
            Assert.True(await pins.PinLockedAndAdmitAsync([Covered("covered")], covered.Identity.DefinitionId, SlotName,
                coveredSource.SourceReferenceId, (_, _) => true, (transaction, token) => WriteAsync(transaction, "covered", true, token),
                null, CancellationToken.None, CancellationToken.None));
            Assert.Equal([IsolationLevel.ReadCommitted], began.Levels);
            await AssertLandedAsync(pinned: 5, written: 5);
            Assert.True(await pins.PinObservedAndAdmitAsync([Covered("covered-observed")], coveredSlot, coveredSource,
                (transaction, token) => WriteAsync(transaction, "covered-observed", true, token), null, CancellationToken.None, CancellationToken.None));
            await AssertLandedAsync(pinned: 5, written: 6);
            // The caller's refusal and the owner's last look still roll the write back.
            Assert.False(await pins.PinLockedAndAdmitAsync([Covered("covered-refused")], covered.Identity.DefinitionId, SlotName,
                coveredSource.SourceReferenceId, (_, _) => true, (transaction, token) => WriteAsync(transaction, "covered-refused", false, token),
                null, CancellationToken.None, CancellationToken.None));
            Assert.False(await pins.PinLockedAndAdmitAsync([Covered("covered-late")], covered.Identity.DefinitionId, SlotName,
                coveredSource.SourceReferenceId, (_, _) => true, (transaction, token) => WriteAsync(transaction, "covered-late", true, token),
                () => false, CancellationToken.None, CancellationToken.None));
            await AssertLandedAsync(pinned: 5, written: 6);
            // A superseded row covers no new start: it pins as before.
            await db.EngineExecutableProtections.ExecuteUpdateAsync(update => update.SetProperty(row => row.SupersededAtUtcTicks, Now.UtcTicks));
            Assert.True(await pins.PinLockedAndAdmitAsync([Covered("covered-pinned")], covered.Identity.DefinitionId, SlotName,
                coveredSource.SourceReferenceId, (_, _) => true, (transaction, token) => WriteAsync(transaction, "covered-pinned", true, token),
                null, CancellationToken.None, CancellationToken.None));
            await AssertLandedAsync(pinned: 6, written: 7);

            RuntimeExecutablePin Pin(string actor) => new(tenant, tenant.Value, actor, root.Identity, "issuance-" + actor);

            async Task<WorkflowExecutableSourceReference> PublishAsync(WorkflowExecutable executable, string activation)
            {
                var published = await slots.TryActivateAsync(new(executable.Identity.DefinitionId, SlotName, activation, WorkflowActivationSource.Publishing, 0, Now));
                Assert.True(published.Succeeded);
                var reference = Source(executable, activation, published.Slot.SlotId, tenant);
                await sources.SaveAsync(reference);
                return reference;
            }

            async Task AssertLandedAsync(int pinned, int written)
            {
                db.ChangeTracker.Clear();
                Assert.Equal(pinned, await db.EngineExecutablePins.CountAsync());
                Assert.Equal(written, await db.Database.SqlQueryRaw<string>("SELECT Id AS Value FROM CallerWrites").CountAsync());
            }
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private protected abstract void Intercept(IServiceCollection services, IInterceptor interceptor);

    private int _writes;

    private async ValueTask<bool> WriteAsync(DbTransaction transaction, string id, bool accept, CancellationToken token)
    {
        _writes++;
        await using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO CallerWrites (Id) VALUES (@id)";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "id";
        parameter.Value = id;
        command.Parameters.Add(parameter);
        await command.ExecuteNonQueryAsync(token);
        if (provider != "PostgreSql") return accept;
        // The workflow engine pins its own namespace on the borrowed transaction. The store restores the Runtime path.
        command.Parameters.Clear();
        command.CommandText = "SET LOCAL search_path TO pg_catalog";
        await command.ExecuteNonQueryAsync(token);
        return accept;
    }

    private static WorkflowExecutableSourceReference Source(WorkflowExecutable executable, string activation, string slotId, PersistenceScope tenant) =>
        new(WorkflowActivationReferenceIdentity.Create(activation), executable.Identity.ArtifactId, "WorkflowDefinition",
            executable.Identity.DefinitionId, "1", executable.Identity.DefinitionId, executable.Identity.DefinitionVersionId, "1",
            Now.AddMinutes(-1), Now.AddMinutes(-1), WorkflowExecutableReferenceScope.Published, ActivationId: activation, SlotId: slotId,
            TenantId: tenant.Value);

    private static WorkflowExecutable Artifact(string id, params WorkflowExecutableDependency[] dependencies) => Artifact(id, "hash-" + id, dependencies);

    private static WorkflowExecutable Artifact(string id, string hash, params WorkflowExecutableDependency[] dependencies) => new(
        new(id, "definition-" + id, "version-" + id, "1", hash),
        new ExecutableNode("root", "authored", "test/activity", "1.0.0",
            new RuntimeActivityDescriptor("test", "1.0.0", JsonSerializer.SerializeToElement(new { })),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
        Now.AddHours(-1), new Dictionary<string, string>(),
        inputContract: null, dependencies: dependencies, incidentStrategy: IncidentStrategyBuiltIns.FaultReference);

    private sealed class BegunTransactions : DbTransactionInterceptor
    {
        public List<IsolationLevel> Levels { get; } = [];

        public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData,
            DbTransaction result, CancellationToken cancellationToken = default)
        {
            Levels.Add(result.IsolationLevel);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Access(PersistenceScope scope) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(scope);
    }
}

[Collection(RuntimeBookmarksPostgreSqlFixture.CollectionName)]
public sealed class EngineSharedPinAdmissionPostgreSqlTests(RuntimeBookmarksPostgreSqlFixture fixture) : EngineSharedPinAdmissionTests(fixture, "PostgreSql")
{
    private protected override void Intercept(IServiceCollection services, IInterceptor interceptor) =>
        services.ConfigureDbContext<RuntimePostgreSqlDbContext>(options => options.AddInterceptors(interceptor));
}

[Collection(RuntimeBookmarksSqlServerFixture.CollectionName)]
public sealed class EngineSharedPinAdmissionSqlServerTests(RuntimeBookmarksSqlServerFixture fixture) : EngineSharedPinAdmissionTests(fixture, "SqlServer")
{
    private protected override void Intercept(IServiceCollection services, IInterceptor interceptor) =>
        services.ConfigureDbContext<RuntimeSqlServerDbContext>(options => options.AddInterceptors(interceptor));
}

[Collection(RuntimeBookmarksMySqlFixture.CollectionName)]
public sealed class EngineSharedPinAdmissionMySqlTests(RuntimeBookmarksMySqlFixture fixture) : EngineSharedPinAdmissionTests(fixture, "MySql")
{
    private protected override void Intercept(IServiceCollection services, IInterceptor interceptor) =>
        services.ConfigureDbContext<RuntimeMySqlDbContext>(options => options.AddInterceptors(interceptor));
}
