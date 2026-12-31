using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.SchemaFinalization;
using Elsa.Persistence.EntityFrameworkCore.Tests;
using Elsa.Persistence.Schema.SchemaFinalization;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Exceptions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

/// <summary>What one write to an executable, a template or a source reference does to the rows it fences, under the schema gate a host runs with.</summary>
public sealed class RuntimeArtifactFenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 8, 0, 0, 0, TimeSpan.Zero);
    private static readonly PersistenceScope Scope = new("physical-shell");

    [Fact]
    public async Task A_scoped_publication_keeps_its_physical_scope_and_its_tenant_through_retirement()
    {
        await using var fixture = await Fixture.Create();
        await using var context = fixture.Open();
        var access = new Accessor();
        var materials = new EfWorkflowExecutableStore(context, access);
        var executable = RuntimeEventExecutableTestFixture.Create("scope-source");
        await materials.SaveAsync(executable);
        var lease = Assert.IsType<WorkflowExecutableRootWriteLease>(await materials.TryAcquireRootWriteLeaseAsync(
            executable.Identity.ArtifactId, "scope-source-lease", Now.AddMinutes(3), Now));
        var references = new EfWorkflowExecutableSourceReferenceStore(context, access, new NoTokens(), new FakeTimeProvider(Now));
        var reference = Reference("protected") with
        {
            ArtifactId = executable.Identity.ArtifactId,
            DefinitionId = executable.Identity.DefinitionId,
            DefinitionVersionId = executable.Identity.DefinitionVersionId,
            SlotId = $"activation-slot:{executable.Identity.DefinitionId.Length}:{executable.Identity.DefinitionId}:default",
            TenantId = "logical-tenant",
            Layout = [new("layout-node", 1, 2)]
        };
        var before = await context.WorkflowExecutableCoordinations.AsNoTracking().SingleAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => references.SaveScopedPublicationAsync(
            reference with { PublicationScope = new PersistenceScope("unrelated-scope") }, executable.Identity, [lease]).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => references.SaveScopedPublicationAsync(
            reference with { SlotId = null }, executable.Identity, [lease]).AsTask());
        Assert.Empty(await context.WorkflowExecutableSourceReferences.AsNoTracking().ToArrayAsync());
        Assert.Equal(before.Revision, (await context.WorkflowExecutableCoordinations.AsNoTracking().SingleAsync()).Revision);

        var saved = await references.SaveScopedPublicationAsync(reference, executable.Identity, [lease]);
        Assert.Equal(Scope, saved.PublicationScope);
        Assert.Equal("logical-tenant", saved.TenantId);
        var found = Assert.IsType<WorkflowExecutableSourceReference>(await references.FindAsync(saved.SourceReferenceId));
        Assert.True(WorkflowExecutableSourceReferenceComparer.SameSnapshot(saved, found));
        await Assert.ThrowsAsync<NotSupportedException>(() => references.SaveAsync(saved).AsTask());
        await Assert.ThrowsAsync<NotSupportedException>(() => references.SaveWithRootWriteLeasesAsync(saved, executable.Identity, [lease]).AsTask());
        var retired = saved.Retire(Now.AddSeconds(1), "retention predecessor witness");
        Assert.True(await references.TryRetireAsync(saved, retired));
        Assert.True(await references.TryRestoreAsync(retired, saved));
        Assert.Equal(Scope, (await references.FindAsync(saved.SourceReferenceId))!.PublicationScope);
        Assert.Equal("logical-tenant", (await references.FindAsync(saved.SourceReferenceId))!.TenantId);
        await materials.ReleaseRootWriteLeaseAsync(lease);
    }

    [Fact]
    public async Task A_host_cannot_downgrade_a_row_that_a_later_version_wrote()
    {
        await using var fixture = await Fixture.Create();
        await using var context = fixture.Open();
        Assert.Throws<EfSchemaWriteRefusedException>(() => RuntimeSchemaWriteVersion.Artifact(context, "1.2.0"));
        Assert.Throws<InvalidOperationException>(() => RuntimeSchemaWriteVersion.For(context, "UnknownArtifactFamily", "1.0.0"));
    }

    [Fact]
    public async Task A_host_cannot_start_a_test_run_once_a_later_version_of_its_scope_is_finalized()
    {
        await using var fixture = await Fixture.Create();
        await using var context = fixture.Open();
        var scopes = new EfWorkflowTestScopeStore(context, new Accessor(), new NoTokens());
        var scope = new WorkflowTestScope("refused-start", Now.AddMinutes(5), Scope.Value, new(WorkflowExecutionPartition.DefaultValue));
        await scopes.CreateAsync(scope, Now);
        await fixture.FinalizeNewerAsync(RuntimeWorkflowTestScopeEfModule.SchemaFamily, RuntimeWorkflowTestScopeEfModule.SchemaVersion);

        await Assert.ThrowsAsync<EfSchemaFamilyWritesRefusedException>(() => scopes.BeginInlineStartAsync(scope, () => Now).AsTask());

        Assert.Null((await scopes.FindAsync(scope.ScopeId))!.InlineStart);
    }

    [Fact]
    public async Task Adopting_an_existing_source_keeps_its_payload_and_advances_the_root_fences()
    {
        await using var fixture = await Fixture.Create();
        await using var context = fixture.Open();
        var materials = new EfWorkflowExecutableStore(context, new Accessor());
        var sources = new EfWorkflowExecutableSourceReferenceStore(context, new Accessor(), new NoTokens(), new FakeTimeProvider(Now));
        var executable = RuntimeEventExecutableTestFixture.Create("adoption");
        await materials.SaveAsync(executable);
        var lease = Assert.IsType<WorkflowExecutableRootWriteLease>(await materials.TryAcquireRootWriteLeaseAsync(
            executable.Identity.ArtifactId, "adoption-lease", Now.AddMinutes(3), Now));
        var reference = Reference("adoption") with { ArtifactId = executable.Identity.ArtifactId, TenantId = Scope.Value };
        await sources.SaveWithRootWriteLeasesAsync(reference, executable.Identity, [lease]);
        var before = await context.WorkflowExecutableSourceReferences.AsNoTracking().SingleAsync();
        var coordination = await context.WorkflowExecutableCoordinations.AsNoTracking().SingleAsync();
        var grant = await context.WorkflowExecutableRootWriteLeases.AsNoTracking().SingleAsync();

        var adopted = await sources.SaveWithRootWriteLeasesAsync(reference with { CreatedAt = Now.AddSeconds(1) }, executable.Identity, [lease]);
        Assert.True(WorkflowExecutableSourceReferenceComparer.SameSnapshot(reference, adopted));
        var after = await context.WorkflowExecutableSourceReferences.AsNoTracking().SingleAsync();
        Assert.Equal(before.ContentJson, after.ContentJson);
        Assert.Equal(before.IncarnationId, after.IncarnationId);
        Assert.Equal(before.Revision + 1, after.Revision);
        Assert.Null(adopted.PublicationScope);
        Assert.Equal(coordination.Revision + 1, (await context.WorkflowExecutableCoordinations.AsNoTracking().SingleAsync()).Revision);
        Assert.Equal(grant.Revision + 1, (await context.WorkflowExecutableRootWriteLeases.AsNoTracking().SingleAsync()).Revision);

        // A failed physical lease fence must roll back the source adoption and coordination together.
        await Assert.ThrowsAsync<WorkflowExecutableRootWriteLeaseLostException>(() => sources.SaveWithRootWriteLeasesAsync(
            reference, executable.Identity, [lease with { ConcurrencyToken = "lost-token" }]).AsTask());
        var unchanged = await context.WorkflowExecutableSourceReferences.AsNoTracking().SingleAsync();
        Assert.Equal(after.Revision, unchanged.Revision);
        Assert.Equal(after.ContentJson, unchanged.ContentJson);
        Assert.Equal(coordination.Revision + 1, (await context.WorkflowExecutableCoordinations.AsNoTracking().SingleAsync()).Revision);
        await materials.ReleaseRootWriteLeaseAsync(lease);
    }

    [Theory]
    [InlineData("workflow")]
    [InlineData("parent")]
    [InlineData("source")]
    [InlineData("publication")]
    public async Task Fencing_a_template_keeps_its_content_and_advances_its_revision(string route)
    {
        await using var fixture = await Fixture.Create();
        await using var context = fixture.Open();
        var template = Template("fence");
        var templates = new EfExecutableActivityTemplateStore(context, new Accessor(), new NoTokens(), new FakeTimeProvider(Now));
        var sources = new EfWorkflowExecutableSourceReferenceStore(context, new Accessor(), new NoTokens());
        var reference = Reference("fence") with { ArtifactId = template.TemplateId, TenantId = Scope.Value };
        var publication = new EfActivityPublicationRuntimeCommit(templates, sources);
        if (route == "publication") Assert.True(await publication.CommitAsync(template, reference));
        else await templates.SaveAsync(template);
        var before = await context.ExecutableActivityTemplates.AsNoTracking().SingleAsync();
        var claim = await context.ExecutableActivityTemplateHashClaims.AsNoTracking().SingleAsync();
        var source = await context.WorkflowExecutableSourceReferences.AsNoTracking().SingleOrDefaultAsync();
        switch (route)
        {
            case "workflow":
                var basis = RuntimeEventExecutableTestFixture.Create("new-referencer");
                await new EfWorkflowExecutableStore(context, new Accessor()).SaveAsync(new WorkflowExecutable(
                    basis.Identity, basis.RootActivity, basis.CreatedAt,
                    new Dictionary<string, string> { ["activity.templateHash"] = template.TemplateHash }, basis.IncidentStrategy));
                Assert.Single(await context.WorkflowExecutables.AsNoTracking().ToArrayAsync());
                break;
            case "parent":
                await templates.SaveAsync(new ExecutableActivityTemplate("new-parent", "new-parent-hash", template.Root,
                    [], [new(template.TemplateId, template.TemplateHash)], [], "test/1", new Dictionary<string, string>(), Now));
                Assert.NotNull(await templates.FindAsync("new-parent"));
                break;
            case "source":
                await sources.SaveAsync(reference);
                Assert.NotNull(await sources.FindAsync(reference.SourceReferenceId));
                break;
            case "publication":
                Assert.False(await publication.CommitAsync(template, reference with { CreatedAt = Now.AddSeconds(1) }));
                var adopted = await context.WorkflowExecutableSourceReferences.AsNoTracking().SingleAsync();
                Assert.Equal(source!.ContentJson, adopted.ContentJson);
                Assert.Equal(source.IncarnationId, adopted.IncarnationId);
                Assert.Equal(source.Revision + 1, adopted.Revision);
                break;
        }

        var after = await context.ExecutableActivityTemplates.AsNoTracking().SingleAsync(row => row.Id == before.Id);
        Assert.Equal(before.ContentJson, after.ContentJson);
        Assert.Equal(before.IncarnationId, after.IncarnationId);
        Assert.Equal(before.Revision + 1, after.Revision);
        var untouchedClaim = await context.ExecutableActivityTemplateHashClaims.AsNoTracking().SingleAsync(row => row.Id == claim.Id);
        Assert.Equal(claim.ContentJson, untouchedClaim.ContentJson);
        Assert.Equal(claim.Revision, untouchedClaim.Revision);
    }

    [Fact]
    public async Task Template_maintenance_keeps_the_material_and_removes_only_the_doomed_source()
    {
        await using var fixture = await Fixture.Create();
        await using var context = fixture.Open();
        var templates = new EfExecutableActivityTemplateStore(context, new Accessor(), new NoTokens());
        var sources = new EfWorkflowExecutableSourceReferenceStore(context, new Accessor(), new NoTokens());
        var template = Template("maintenance");
        await templates.SaveAsync(template);
        var retired = (Reference("maintenance") with { ArtifactId = template.TemplateId, TenantId = Scope.Value })
            .Retire(Now, "doomed");
        await sources.SaveAsync(retired);
        var live = Reference("still-live") with { ArtifactId = template.TemplateId, TenantId = Scope.Value };
        await sources.SaveAsync(live);
        var before = await context.ExecutableActivityTemplates.AsNoTracking().SingleAsync();
        var claim = await context.ExecutableActivityTemplateHashClaims.AsNoTracking().SingleAsync();
        Assert.True(await templates.TryDeleteDoomedReferenceAsync(retired, Now.AddSeconds(1)));
        Assert.Null(await sources.FindAsync(retired.SourceReferenceId));
        var retained = Assert.IsType<WorkflowExecutableSourceReference>(await sources.FindAsync(live.SourceReferenceId));
        Assert.True(WorkflowExecutableSourceReferenceComparer.SameSnapshot(live, retained));
        var after = await context.ExecutableActivityTemplates.AsNoTracking().SingleAsync();
        var afterClaim = await context.ExecutableActivityTemplateHashClaims.AsNoTracking().SingleAsync();
        Assert.Equal(before.ContentJson, after.ContentJson);
        Assert.Equal(claim.ContentJson, afterClaim.ContentJson);
        Assert.Equal(before.IncarnationId, after.IncarnationId);
        Assert.Equal(claim.IncarnationId, afterClaim.IncarnationId);
        Assert.Equal(before.Revision + 1, after.Revision);
        Assert.Equal(claim.Revision + 1, afterClaim.Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_template_unit_rolls_back_revisions_and_reference_effects(bool maintenance)
    {
        await using var fixture = await Fixture.Create();
        var template = Template("rollback");
        var reference = Reference("rollback") with { ArtifactId = template.TemplateId, TenantId = Scope.Value };
        if (maintenance) reference = reference.Retire(Now, "doomed");
        ExecutableActivityTemplateEntity before;
        ExecutableActivityTemplateHashClaimEntity claim;
        WorkflowExecutableSourceReferenceEntity source;
        await using (var seed = fixture.Open())
        {
            await new EfExecutableActivityTemplateStore(seed, new Accessor(), new NoTokens()).SaveAsync(template);
            await new EfWorkflowExecutableSourceReferenceStore(seed, new Accessor(), new NoTokens()).SaveAsync(reference);
            before = await seed.ExecutableActivityTemplates.AsNoTracking().SingleAsync();
            claim = await seed.ExecutableActivityTemplateHashClaims.AsNoTracking().SingleAsync();
            source = await seed.WorkflowExecutableSourceReferences.AsNoTracking().SingleAsync();
        }
        var failure = new FailAfterArtifactSave();
        await using (var failing = fixture.Open(failure: failure))
        {
            var templates = new EfExecutableActivityTemplateStore(failing, new Accessor(), new NoTokens(), new FakeTimeProvider(Now));
            if (maintenance)
                await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() =>
                    templates.TryDeleteDoomedReferenceAsync(reference, Now.AddSeconds(1)).AsTask());
            else
                await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() =>
                    templates.SaveWithReferenceAsync(template, reference).AsTask());
        }
        Assert.Equal(1, failure.Saves);
        await using var fresh = fixture.Open();
        var after = await fresh.ExecutableActivityTemplates.AsNoTracking().SingleAsync();
        var afterClaim = await fresh.ExecutableActivityTemplateHashClaims.AsNoTracking().SingleAsync();
        var afterSource = await fresh.WorkflowExecutableSourceReferences.AsNoTracking().SingleAsync();
        Assert.Equal(before.Revision, after.Revision);
        Assert.Equal(claim.Revision, afterClaim.Revision);
        Assert.Equal(source.Revision, afterSource.Revision);
        Assert.Equal(before.ContentJson, after.ContentJson);
        Assert.Equal(claim.ContentJson, afterClaim.ContentJson);
        Assert.Equal(source.ContentJson, afterSource.ContentJson);
    }

    private static ExecutableActivityTemplate Template(string id)
    {
        var executable = RuntimeEventExecutableTestFixture.Create(id);
        return new(id, id + "-hash", executable.RootActivity, [], [], [], "test/1", new Dictionary<string, string>(), Now);
    }

    private sealed class FailAfterArtifactSave : SaveChangesInterceptor
    {
        public int Saves { get; private set; }
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            Saves++;
            throw new IOException("Controlled failure after artifact SQL, before transaction commit.");
        }
    }

    private static WorkflowExecutableSourceReference Reference(string activation) => new(
        WorkflowActivationReferenceIdentity.Create(activation), "artifact", "definition", "source", "1", "definition", "version", "1",
        Now, Now, WorkflowExecutableReferenceScope.Published, ActivationId: activation,
        SlotId: "activation-slot:10:definition:default");

    private sealed class Accessor : IPersistenceAccessContextAccessor
    { public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(Scope); }
    private sealed class NoTokens : IRuntimeRecoveryContinuationCodec
    {
        public string Encode(string purpose, ReadOnlySpan<byte> payload) => throw new NotSupportedException();
        public byte[] Decode(string purpose, string token) => throw new NotSupportedException();
        public string EncodeJson(string purpose, ReadOnlySpan<byte> payload) => Encode(purpose, payload);
        public byte[] DecodeJson(string purpose, string token) => Decode(purpose, token);
    }
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection connection = new("Data Source=:memory:");
        private readonly EfSchemaFinalizationGates gates = new();
        private readonly ServiceProvider services;
        private readonly EfSchemaModuleGate gate;
        private Fixture()
        {
            services = new ServiceCollection().AddSingleton(gates).BuildServiceProvider();
            gate = new(EfSchemaModuleFamilies.ForContext(typeof(RuntimeDbContext))!, null, new(), new());
        }
        public static async Task<Fixture> Create()
        {
            var fixture = new Fixture(); await fixture.connection.OpenAsync();
            await using var context = fixture.Open(); await context.Database.EnsureCreatedAsync();
            await fixture.gate.ActivateAsync(context); fixture.gates.Register(typeof(RuntimeDbContext), fixture.gate);
            return fixture;
        }
        public RuntimeSqliteDbContext Open(SaveChangesInterceptor? failure = null)
        {
            var builder = new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).UseApplicationServiceProvider(services);
            EfSchemaWriteGateInterceptor.EnsureAdded(builder);
            if (failure is not null) builder.AddInterceptors(failure);
            return new(builder.Options);
        }
        /// <summary>What a newer host leaves behind: the family finalized at a version this one cannot read, and seen by its gate.</summary>
        public async Task FinalizeNewerAsync(string family, string current)
        {
            await using var context = Open();
            await EfSchemaFinalizationTestSupport.FinalizeAsync(new EfSchemaFinalizationStore(context), family, [current, "99.0.0"], "99.0.0");
            await gate.RefreshAsync(context);
        }
        public async ValueTask DisposeAsync() { await services.DisposeAsync(); await connection.DisposeAsync(); }
    }
}
