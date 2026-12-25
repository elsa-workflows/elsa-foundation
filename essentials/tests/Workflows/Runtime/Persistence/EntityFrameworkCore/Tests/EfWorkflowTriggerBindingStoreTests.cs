using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Services.Triggers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using System.Data.Common;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

public sealed class EfWorkflowTriggerBindingStoreTests
{
    [Fact]
    public async Task Metadata_order_is_a_no_op_but_key_casing_and_opaque_code_units_change_content()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        var binding = Binding("json", null, "stimulus") with { Metadata = new Dictionary<string, string> { ["A"] = "one", ["b"] = "two" } };
        await store.SaveAsync(binding);
        await store.SaveAsync(binding with { Metadata = new Dictionary<string, string> { ["b"] = "two", ["A"] = "one" } });
        Assert.Equal(1, await context.WorkflowTriggerBindings.Select(x => x.Revision).SingleAsync());
        await store.SaveAsync(binding with { Metadata = new Dictionary<string, string> { ["a"] = "one", ["b"] = "two" } });
        Assert.Equal(2, await context.WorkflowTriggerBindings.Select(x => x.Revision).SingleAsync());

        // SQLite storage uses escaped UTF-16 identities; the content comparison must not collapse
        // distinct code units through UTF-8 replacement fallback.
        await store.SaveAsync(binding with { Metadata = new Dictionary<string, string> { ["A"] = "one\ud800" } });
        await store.SaveAsync(binding with { Metadata = new Dictionary<string, string> { ["A"] = "one\ud801" } });
        Assert.Equal(4, await context.WorkflowTriggerBindings.Select(x => x.Revision).SingleAsync());
    }

    [Fact]
    public void Registration_is_explicit_and_uses_the_shared_operational_context()
    {
        var services = new ServiceCollection();
        WorkflowPublicationDefaults.Add(services);
        services.AddRuntimeArtifactsEntityFrameworkCore(new RuntimeArtifactsEntityFrameworkCoreOptions
        {
            Provider = "Sqlite", ConnectionString = "Data Source=:memory:"
        });
        services.AddRuntimeWorkflowTriggerBindingEntityFrameworkCore();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.IsType<EfWorkflowTriggerBindingStore>(scope.ServiceProvider.GetRequiredService<IWorkflowTriggerBindingStore>());
        Assert.IsType<WorkflowTriggerBindingStoreBackend>(provider.GetRequiredService<WorkflowTriggerBindingStoreBackend>());
        Assert.IsType<RuntimeSqliteDbContext>(scope.ServiceProvider.GetRequiredService<RuntimeDbContext>());
    }

    [Fact]
    public void Registration_rejects_and_rolls_back_an_unowned_trigger_binding_descriptor()
    {
        var services = new ServiceCollection();
        WorkflowPublicationDefaults.Add(services);
        services.AddRuntimeArtifactsEntityFrameworkCore(new RuntimeArtifactsEntityFrameworkCoreOptions
        {
            Provider = "Sqlite", ConnectionString = "Data Source=:memory:"
        });
        services.AddScoped<IWorkflowTriggerBindingStore, InMemoryWorkflowTriggerBindingStore>();
        var before = services.ToArray();

        Assert.Throws<InvalidOperationException>(() => services.AddRuntimeWorkflowTriggerBindingEntityFrameworkCore());
        Assert.Equal(before, services);
    }

    [Fact]
    public void Registration_rolls_back_provider_owned_state_when_a_selected_backend_withdrawal_fails()
    {
        var services = new ServiceCollection();
        services.AddRuntimeArtifactsEntityFrameworkCore(new RuntimeArtifactsEntityFrameworkCoreOptions
        {
            Provider = "Sqlite", ConnectionString = "Data Source=:memory:"
        });
        var state = new MutableRegistrationState();
        services.AddSingleton<IRuntimePersistenceRegistrationState>(state);
        services.AddScoped<InMemoryWorkflowTriggerBindingStore>();
        var concrete = services.Last();
        var contract = ServiceDescriptor.Scoped<IWorkflowTriggerBindingStore>(provider =>
            provider.GetRequiredService<InMemoryWorkflowTriggerBindingStore>());
        ((IServiceCollection)services).Add(contract);
        WorkflowTriggerBindingStoreBackend.Register(services, new(
            WorkflowTriggerBindingStoreBackend.InMemory, contract, concrete,
            _ => { state.Version++; throw new InvalidOperationException("Late backend withdrawal failed."); }));
        var before = services.ToArray();

        Assert.Throws<InvalidOperationException>(() => services.AddRuntimeWorkflowTriggerBindingEntityFrameworkCore());
        Assert.Equal(before, services);
        Assert.Equal(0, state.Version);
        WorkflowTriggerBindingStoreBackend.Find(services)!.EnsureOwnsRegisteredContract(services);
    }

    [Fact]
    public async Task Revisions_are_positive_monotonic_and_optimistic_concurrency_tokens()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var property = context.Model.FindEntityType(typeof(WorkflowTriggerBindingEntity))!.FindProperty(nameof(WorkflowTriggerBindingEntity.Revision))!;
        Assert.True(property.IsConcurrencyToken);

        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        var binding = Binding("revision", null, "revision-a");
        await store.SaveAsync(binding);
        Assert.Equal(1, await context.WorkflowTriggerBindings.Select(x => x.Revision).SingleAsync());
        await store.SaveAsync(binding with { StimulusHash = "revision-b" });
        Assert.Equal(2, await context.WorkflowTriggerBindings.Select(x => x.Revision).SingleAsync());
    }

    [Fact]
    public async Task Stores_are_scoped_bounded_and_activation_transitions_are_atomic()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        var first = Binding("a", "activation-a", "hash-a");
        var second = Binding("b", "activation-a", "hash-b");
        await store.PrepareActivationAsync("activation-a", [first, second]);
        Assert.Equal(new[] { first.TriggerBindingId, second.TriggerBindingId }.Order(StringComparer.Ordinal),
            (await store.ListByActivationAsync(new WorkflowTriggerBindingActivationPageQuery("activation-a"))).Items.Select(x => x.TriggerBindingId));
        Assert.Empty((await store.ListByStimulusAsync(new WorkflowTriggerBindingPageQuery("Event", "hash-a"))).Items);
        await store.ActivateAsync("activation-a", null);
        Assert.Single((await store.ListByStimulusAsync(new WorkflowTriggerBindingPageQuery("Event", "hash-a"))).Items);
        Assert.Equal(2, await store.DeleteByArtifactAsync("artifact-a"));
        Assert.Empty((await store.ListByActivationAsync(new WorkflowTriggerBindingActivationPageQuery("activation-a"))).Items);

        var other = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-b"));
        await other.SaveAsync(Binding("a", null, "hash-a"));
        Assert.Empty((await store.ListByStimulusTypeAsync(new WorkflowTriggerBindingTypePageQuery("Event"))).Items);
        Assert.Single((await other.ListByStimulusTypeAsync(new WorkflowTriggerBindingTypePageQuery("Event"))).Items);
    }

    [Fact]
    public async Task Listing_bindings_seeks_the_index_of_what_it_lists_by()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var plans = new QueryPlans();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).AddInterceptors(plans).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));

        await AssertSeeks("StimulusLookupKey", () => store.ListByStimulusAsync(new WorkflowTriggerBindingPageQuery("Event", "hash-a")));
        await AssertSeeks("StimulusTypeLookupKey", () => store.ListByStimulusTypeAsync(new WorkflowTriggerBindingTypePageQuery("Event")));
        await AssertSeeks("ArtifactIdHash", () => store.ListByArtifactAsync(new WorkflowTriggerBindingArtifactPageQuery("artifact-a")));
        await AssertSeeks("ActivationIdHash", () => store.ListByActivationAsync(new WorkflowTriggerBindingActivationPageQuery("activation-a")));

        async Task AssertSeeks(string column, Func<ValueTask<WorkflowTriggerBindingPage>> list)
        {
            plans.Lines.Clear();
            await list();
            var reads = plans.Lines.Where(line => line.StartsWith("SEARCH", StringComparison.Ordinal) || line.StartsWith("SCAN", StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(reads);
            Assert.All(reads, line => Assert.Contains($"{column}=?", line, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Preparation_reconciles_activation_rows_saved_before_projection_state()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        var binding = Binding("saved-first", "activation-saved-first", "saved-first-hash");

        await store.SaveAsync(binding);
        await store.PrepareActivationAsync(binding.ActivationId!, [binding]);

        var row = await context.WorkflowTriggerBindings.SingleAsync();
        Assert.Equal(2, row.Revision);
        Assert.Equal(binding.TriggerBindingId, (await store.ListByActivationAsync(new WorkflowTriggerBindingActivationPageQuery(binding.ActivationId!))).Items.Single().TriggerBindingId);
    }

    [Fact]
    public void Registration_replaces_the_stock_trigger_default_when_the_feature_has_run()
    {
        var services = new ServiceCollection();
        WorkflowPublicationDefaults.Add(services);
        services.AddRuntimeArtifactsEntityFrameworkCore(new RuntimeArtifactsEntityFrameworkCoreOptions
        {
            Provider = "Sqlite", ConnectionString = "Data Source=:memory:"
        });

        services.AddRuntimeWorkflowTriggerBindingEntityFrameworkCore();

        Assert.IsType<EfWorkflowTriggerBindingStore>(services.BuildServiceProvider().GetRequiredService<IWorkflowTriggerBindingStore>());
    }

    [Fact]
    public async Task Continuation_is_query_bound_and_projection_corruption_fails_closed()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        await store.SaveAsync(Binding("a", null, "hash-a"));
        await store.SaveAsync(Binding("b", null, "hash-b"));
        var page = await store.ListByStimulusTypeAsync(new WorkflowTriggerBindingTypePageQuery("Event", 1));
        Assert.NotNull(page.NextContinuationToken);
        var next = await store.ListByStimulusTypeAsync(new WorkflowTriggerBindingTypePageQuery("Event", 1, page.NextContinuationToken));
        Assert.Single(next.Items);
        await Assert.ThrowsAsync<ArgumentException>(() => store.ListByStimulusTypeAsync(new WorkflowTriggerBindingTypePageQuery("Other", 1, page.NextContinuationToken)).AsTask());
        var row = await context.WorkflowTriggerBindings.FirstAsync();
        row.StimulusLookupKey = "corrupt";
        await context.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ListByStimulusTypeAsync(new WorkflowTriggerBindingTypePageQuery("Event")).AsTask());
    }

    [Fact]
    public async Task A_skewed_binding_row_that_also_fails_an_integrity_invariant_reports_skew()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        await store.SaveAsync(Binding("skew", null, "hash-skew"));

        // The composite identity this build recomputes from the row no longer matches it, which is what
        // a shape change looks like from here. The version moved, so that is the diagnosis (#1950).
        var drifted = EfRelationalIdentity.Encode("drifted-binding");
        await context.WorkflowTriggerBindings.ExecuteUpdateAsync(row => row
            .SetProperty(x => x.SchemaVersion, "2")
            .SetProperty(x => x.TriggerBindingId, drifted));
        context.ChangeTracker.Clear();

        var skew = await Assert.ThrowsAsync<EfSchemaVersionSkewException>(
            () => store.ListByStimulusTypeAsync(new WorkflowTriggerBindingTypePageQuery("Event")).AsTask());
        Assert.Equal("RuntimeTriggerBinding", skew.Family);
        Assert.Equal("2", skew.Found);
        Assert.Equal(RuntimeTriggerBindingEfModule.SemanticReservationsSchemaVersion, skew.Expected);
    }

    [Fact]
    public async Task Preparation_is_idempotent_but_conflicting_replay_and_missing_rows_fail_closed()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        var binding = Binding("a", "activation-a", "hash-a");
        await store.PrepareActivationAsync("activation-a", [binding]);
        await store.PrepareActivationAsync("activation-a", [binding]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PrepareActivationAsync("activation-a", [Binding("b", "activation-a", "hash-b")]).AsTask());

        context.WorkflowTriggerBindings.RemoveRange(context.WorkflowTriggerBindings);
        await context.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ActivateAsync("activation-a", null).AsTask());
    }

    [Fact]
    public async Task Activation_delete_fails_closed_when_a_binding_row_is_corrupt()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        await store.PrepareActivationAsync("activation-corrupt-row", [Binding("corrupt-row", "activation-corrupt-row", "corrupt-row-hash")]);
        var row = await context.WorkflowTriggerBindings.SingleAsync();
        row.ContentJson = "corrupt";
        await context.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidDataException>(() => store.DeleteByActivationAsync("activation-corrupt-row").AsTask());
        Assert.Single(await context.WorkflowTriggerBindings.AsNoTracking().ToArrayAsync());
        Assert.Single(await context.WorkflowTriggerBindingProjectionStates.AsNoTracking().ToArrayAsync());
    }

    [Fact]
    public async Task Activation_delete_fails_closed_when_projection_state_is_corrupt()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        await store.PrepareActivationAsync("activation-corrupt-state", [Binding("corrupt-state", "activation-corrupt-state", "corrupt-state-hash")]);
        var state = await context.WorkflowTriggerBindingProjectionStates.SingleAsync();
        state.ContentJson = "corrupt";
        await context.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidDataException>(() => store.DeleteByActivationAsync("activation-corrupt-state").AsTask());
        Assert.Single(await context.WorkflowTriggerBindings.AsNoTracking().ToArrayAsync());
        Assert.Single(await context.WorkflowTriggerBindingProjectionStates.AsNoTracking().ToArrayAsync());
    }

    [Fact]
    public async Task Activation_replaces_only_the_prior_active_projection_and_split_artifacts_roll_back()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        await store.PrepareActivationAsync("old", [Binding("old", "old", "old-hash", "artifact-old")]);
        await store.ActivateAsync("old", null);
        await store.PrepareActivationAsync("new", [Binding("new", "new", "new-hash", "artifact-new")]);
        await store.ActivateAsync("new", "old");
        Assert.Empty((await store.ListByStimulusAsync(new WorkflowTriggerBindingPageQuery("Event", "old-hash"))).Items);
        Assert.Single((await store.ListByStimulusAsync(new WorkflowTriggerBindingPageQuery("Event", "new-hash"))).Items);

        await store.PrepareActivationAsync("split", [Binding("split-a", "split", "split-a", "artifact-a"), Binding("split-b", "split", "split-b", "artifact-b")]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteByArtifactAsync("artifact-a").AsTask());
        Assert.Equal(2, (await store.ListByActivationAsync(new WorkflowTriggerBindingActivationPageQuery("split"))).Items.Count);
    }

    /// <summary>
    /// A second switch of an activation another context has switched since this one last read it finds the switch made and
    /// writes nothing. It used to fail on the revisions its context still tracked, which made the second of two completions
    /// of one slot fail (#2265). A switch now starts every attempt from a cleared tracker, so what this pins is the outcome,
    /// a no-op success that moves no revision, not the tracking.
    /// </summary>
    [Fact]
    public async Task A_switch_another_context_already_made_is_a_no_op_that_moves_no_revision()
    {
        const string connectionString = "Data Source=file:trigger-binding-cas;Mode=Memory;Cache=Shared";
        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync();
        await using var contextA = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connectionString).Options);
        await using var contextB = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connectionString).Options);
        await contextA.Database.EnsureCreatedAsync();
        var binding = Binding("cas", "activation-cas", "cas-hash");
        var storeA = new EfWorkflowTriggerBindingStore(contextA, new Accessor("tenant-a"));
        var storeB = new EfWorkflowTriggerBindingStore(contextB, new Accessor("tenant-a"));
        await storeA.PrepareActivationAsync("activation-cas", [binding]);

        // B tracks the state and row as they were before A's switch, as it did when this failed.
        _ = await contextB.WorkflowTriggerBindingProjectionStates.SingleAsync();
        _ = await contextB.WorkflowTriggerBindings.ToArrayAsync();
        await storeA.ActivateAsync("activation-cas", null);
        var switched = await Revisions(contextA);

        await storeB.ActivateAsync("activation-cas", null);

        Assert.Empty(contextB.ChangeTracker.Entries());
        Assert.Equal(switched, await Revisions(contextA));
        Assert.Equal(WorkflowActivationProjectionState.Active, await storeB.FindActivationStateAsync("activation-cas"));
        Assert.True((await storeA.ListByStimulusAsync(new WorkflowTriggerBindingPageQuery("Event", "cas-hash"))).Items.Single().IsActive);

        static async Task<(long State, long Row)> Revisions(RuntimeDbContext context) => (
            (await context.WorkflowTriggerBindingProjectionStates.AsNoTracking().SingleAsync()).Revision,
            (await context.WorkflowTriggerBindings.AsNoTracking().SingleAsync()).Revision);
    }

    /// <summary>
    /// The direction a retry must not hide: rows that disagree with a projection state that stood still while they were
    /// read are corrupt, and reading the projection's state fails as such at once, rather than being retried as a
    /// concurrent switch until it reads as one (#2265). This guards against a fix that retries too eagerly; it passes
    /// without the #2265 fix too, which reported every disagreement as corrupt.
    /// </summary>
    [Fact]
    public async Task Activation_state_whose_rows_disagree_with_a_state_that_stood_still_is_reported_corrupt()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        await store.PrepareActivationAsync("activation-a", [Binding("a", "activation-a", "hash-a")]);
        await store.ActivateAsync("activation-a", null);
        var state = await context.WorkflowTriggerBindingProjectionStates.SingleAsync();
        state.IsActive = false;
        await context.SaveChangesAsync();

        var corrupt = await Assert.ThrowsAsync<InvalidDataException>(() => store.FindActivationStateAsync("activation-a").AsTask());

        Assert.Equal("Trigger-binding activation projection 'activation-a' does not match its rows.", corrupt.Message);
    }

    [Fact]
    public async Task Artifact_delete_validates_activationless_authoritative_rows_before_removing_them()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        await store.SaveAsync(Binding("corrupt-delete", null, "corrupt-delete-hash", "corrupt-delete-artifact"));
        var row = await context.WorkflowTriggerBindings.SingleAsync();
        row.StimulusTypeLookupKey = "corrupt";
        await context.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidDataException>(() => store.DeleteByArtifactAsync("corrupt-delete-artifact").AsTask());
        Assert.Equal(1, await context.WorkflowTriggerBindings.CountAsync());
    }

    [Theory]
    [InlineData("envelope")]
    [InlineData("active-state")]
    public async Task Activation_rejects_corrupt_projection_state_without_changing_binding_rows(string corruption)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var store = new EfWorkflowTriggerBindingStore(context, new Accessor("tenant-a"));
        await store.PrepareActivationAsync("activation-a", [Binding("state", "activation-a", "state-hash")]);
        var state = await context.WorkflowTriggerBindingProjectionStates.SingleAsync();
        if (corruption == "envelope") state.ContentJson = "corrupt";
        else state.IsActive = true;
        await context.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidDataException>(() => store.ActivateAsync("activation-a", null).AsTask());
        Assert.False((await context.WorkflowTriggerBindings.AsNoTracking().SingleAsync()).IsActive);
    }

    private static WorkflowTriggerBinding Binding(string id, string? activationId, string stimulusHash, string artifactId = "artifact-a") =>
        new(WorkflowTriggerBinding.BuildId(activationId is null ? artifactId : activationId, artifactId, "node-" + id, stimulusHash), artifactId, "definition-a", "1", "artifact-hash", "node-" + id, "Event", stimulusHash, null, new Dictionary<string, string> { ["k"] = id }, DateTimeOffset.UnixEpoch, activationId, activationId is null ? null : "slot-a");

    /// <summary>Keeps the plan SQLite chooses for every query of a context.</summary>
    private sealed class QueryPlans : DbCommandInterceptor
    {
        public List<string> Lines { get; } = [];

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await using var explain = command.Connection!.CreateCommand();
            explain.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
            foreach (SqliteParameter parameter in command.Parameters) explain.Parameters.Add(new SqliteParameter(parameter.ParameterName, parameter.Value));
            await using var reader = await explain.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) Lines.Add(reader.GetString(3));
            return result;
        }
    }

    private sealed class Accessor(string scope) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current { get; } = PersistenceAccessContext.Scoped(new PersistenceScope(scope));
    }

    private sealed class MutableRegistrationState : IRuntimePersistenceRegistrationState
    {
        public int Version { get; set; }
        public IRuntimePersistenceRegistrationSnapshot CaptureSnapshot() => new Snapshot(this, Version);

        private sealed class Snapshot(MutableRegistrationState state, int version) : IRuntimePersistenceRegistrationSnapshot
        {
            public void Rollback() => state.Version = version;
        }
    }
}
