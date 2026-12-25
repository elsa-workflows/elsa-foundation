using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Services;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Services;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Design.Persistence.EntityFrameworkCore;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Graph.Design.Services;
using Elsa.Activities.Primitives.Activities;
using Elsa.Events;
using Elsa.Expressions.Core.Models;
using Elsa.Persistence.Core.Contracts;
using Elsa.Serialization.Testing;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Validations;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Publishing.Api.Services;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Core.Services;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Options = Microsoft.Extensions.Options.Options;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Tests;

/// <summary>
/// Graph composites a reconciliation source owns publish when they use other activity versions, through the real Graph
/// provider, template compiler and EF source commit. S uses the WriteLine, T uses S.
/// </summary>
public sealed class SourceOwnedGraphDependencyTests : IAsyncLifetime
{
    private static readonly TestAccess Access = TestAccess.Scoped("default");
    private SqliteTestDatabase publishing = null!;
    private SqliteTestDatabase activitiesDesign = null!;
    private SqliteTestDatabase runtime = null!;

    public async Task InitializeAsync()
    {
        publishing = await SqliteTestDatabase.CreateAsync<PublishingSnapshotReviewSqliteDbContext>(options => new(options));
        activitiesDesign = await SqliteTestDatabase.CreateAsync<ActivitiesDesignSqliteDbContext>(options => new(options));
        runtime = await SqliteTestDatabase.CreateAsync<RuntimeSqliteDbContext>(options => new(options));
    }

    public async Task DisposeAsync()
    {
        await publishing.DisposeAsync();
        await activitiesDesign.DisposeAsync();
        await runtime.DisposeAsync();
    }

    [Fact]
    public async Task Source_owned_composites_that_use_class_and_composite_versions_publish_with_edges_and_projection()
    {
        await using var scope = OpenScope();
        // Until somebody opens the usage view there is none, and publishing does not start one.
        scope.Design.ActivityDependencyProjections.Add(new ActivityDependencyProjectionState { Id = ActivityDependencyProjectionState.CurrentId, RebuildId = "first" });
        await scope.Design.SaveChangesAsync();
        scope.Design.ChangeTracker.Clear();
        var writeLine = await PublishWriteLineAsync(scope);

        var s = await PublishGraphAsync(scope, "source-s", "Migrated.S", writeLine, childIsWriteLine: true);
        var t = await PublishGraphAsync(scope, "source-t", "Migrated.T", "source-s", childIsWriteLine: false);

        Assert.True(s.IsPublished, string.Join(",", s.Diagnostics.Select(x => x.Code)));
        Assert.True(t.IsPublished, string.Join(",", t.Diagnostics.Select(x => x.Code)));
        scope.Design.ChangeTracker.Clear();
        var edges = await scope.Design.ActivityDependencyEdges.AsNoTracking().OrderBy(x => x.OwnerVersionId).ToListAsync();
        Assert.Equal([("source-s", writeLine), ("source-t", "source-s")], edges.Select(x => (x.OwnerVersionId, x.DependencyVersionId)));
        var publications = await scope.Design.ActivityDefinitionVersionPublications.AsNoTracking().ToDictionaryAsync(x => x.DefinitionVersionId);
        Assert.All(edges, edge => Assert.Equal(publications[edge.OwnerVersionId].TemplateHash, edge.OwnerTemplateHash));
        Assert.All(edges, edge => Assert.Equal(publications[edge.DependencyVersionId].TemplateHash, edge.DependencyTemplateHash));

        var projection = Assert.Single(await scope.Design.ActivityDependencyProjections.AsNoTracking().ToListAsync());
        Assert.Equal(
            [("ActivityVersion", "source-s", writeLine), ("ActivityVersion", "source-t", "source-s")],
            projection.Items.Select(x => (x.Owner.Kind, x.Owner.VersionId!, x.Dependency.VersionId!)).OrderBy(x => x.Item2, StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_composite_tried_before_the_composite_it_uses_is_refused_then_published_once_that_one_is()
    {
        // The order a reconciliation pass with T listed before S tries them in: T, S, then T again in a retry round.
        await using var scope = OpenScope();
        var writeLine = await PublishWriteLineAsync(scope);

        var early = await PublishGraphAsync(scope, "source-t", "Migrated.T", "source-s", childIsWriteLine: false);
        var s = await PublishGraphAsync(scope, "source-s", "Migrated.S", writeLine, childIsWriteLine: true);
        var retried = await PublishGraphAsync(scope, "source-t", "Migrated.T", "source-s", childIsWriteLine: false);

        Assert.False(early.IsPublished);
        Assert.Contains(early.Diagnostics, x => x.Code == "activity.dependency.version-not-found");
        Assert.True(s.IsPublished);
        Assert.True(retried.IsPublished, string.Join(",", retried.Diagnostics.Select(x => x.Code)));
        scope.Design.ChangeTracker.Clear();
        Assert.Equal(2, await scope.Design.ActivityDependencyEdges.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task A_source_owned_composite_that_uses_an_unknown_version_is_refused_and_nothing_is_stored()
    {
        await using var scope = OpenScope();

        var result = await PublishGraphAsync(scope, "source-w", "Migrated.W", "no-such-version", childIsWriteLine: false);

        Assert.False(result.IsPublished);
        var diagnostic = Assert.Single(result.Diagnostics, x => x.Code == "activity.dependency.version-not-found");
        Assert.Contains("no-such-version", diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(await scope.Design.ActivityDefinitionVersionPublications.AsNoTracking().ToListAsync());
        Assert.Empty(await scope.Design.ActivityDependencyEdges.AsNoTracking().ToListAsync());
        Assert.Empty(await scope.Runtime.ExecutableActivityTemplates.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Publishing_an_already_published_source_owned_composite_again_writes_no_new_edges()
    {
        await using var scope = OpenScope();
        var writeLine = await PublishWriteLineAsync(scope);

        var first = await PublishGraphAsync(scope, "source-s", "Migrated.S", writeLine, childIsWriteLine: true);
        var again = await PublishGraphAsync(scope, "source-s", "Migrated.S", writeLine, childIsWriteLine: true);

        Assert.True(first.IsPublished);
        Assert.True(again.IsPublished);
        scope.Design.ChangeTracker.Clear();
        Assert.Single(await scope.Design.ActivityDependencyEdges.AsNoTracking().ToListAsync());
    }

    private ActivityPublicationScope OpenScope() => new(
        PublishingNativeProvider.Sqlite.Publishing(publishing.ConnectionString, []),
        PublishingNativeProvider.Sqlite.Design(activitiesDesign.ConnectionString, []),
        PublishingNativeProvider.Sqlite.Runtime(runtime.ConnectionString, []),
        Access);

    private static async Task<string> PublishWriteLineAsync(ActivityPublicationScope scope)
    {
        const string versionId = "write-line-version";
        await using var module = new ServiceCollection().AddActivity<WriteLine>().BuildServiceProvider();
        var row = Assert.Single(await new ClrActivityReconciliationSource(
            Options.Create(new ClrReconciliationOptions()), module.GetRequiredService<IActivityRegistry>()).Read(CancellationToken.None));
        var definition = new ActivityDefinition { Id = "write-line-definition", ActivityTypeKey = row.ActivityTypeKey, Category = "Tests" };
        var version = new ActivityDefinitionVersion(row.Version, definition.Id)
        {
            Id = versionId,
            Definition = definition,
            ProviderKey = row.ProviderKey,
            ProviderSchemaVersion = row.ProviderSchemaVersion,
            ConsumerKey = row.ConsumerKey,
            ConsumerSchemaVersion = row.ConsumerSchemaVersion,
            DescriptorPayload = WorkflowReconciliationPass.Serializer.SerializeToElement(row.Descriptor),
            SourceKind = "CLR",
            SourceId = row.ActivityTypeKey,
            Hash = "source-content-" + versionId,
            Inputs = row.Inputs,
            Outputs = row.Outputs,
            DesignFacets = row.DesignFacets
        };
        var publisher = new SourceOwnedActivityVersionPublisher(scope.SourceCommand, scope.DesignStores, ReconcilerColdStartRace.CreateNodeCompiler(),
            TimeProvider.System, NullLogger<SourceOwnedActivityVersionPublisher>.Instance);
        Assert.True((await publisher.PublishAsync(definition, version)).IsPublished);
        return versionId;
    }

    /// <summary>Publishes a graph with one child: the WriteLine, which gets its text, or another composite version.</summary>
    private static async Task<ActivitySourceVersionPublicationResult> PublishGraphAsync(
        ActivityPublicationScope scope, string versionId, string activityTypeKey, string childVersion, bool childIsWriteLine)
    {
        var serializer = WorkflowReconciliationPass.Serializer;
        IReadOnlyList<ArgumentState> childInputs = childIsWriteLine
            ? [new("text", new ArgumentValue(serializer.SerializeToElement("source-owned child"), "Literal"), null, null, null, null)]
            : [];
        var definition = new ActivityDefinition { Id = activityTypeKey + "-definition", ActivityTypeKey = activityTypeKey, Category = "Tests" };
        var version = new ActivityDefinitionVersion("1.0.0", definition.Id)
        {
            Id = versionId,
            Definition = definition,
            ProviderKey = GraphActivityProvider.Key,
            ProviderSchemaVersion = "1",
            ConsumerKey = GraphActivityProvider.RuntimeConsumerKey,
            ConsumerSchemaVersion = "1",
            DescriptorPayload = serializer.SerializeToElement(new
            {
                rootActivity = new ActivityNode("body", childVersion, childInputs, []),
                variables = Array.Empty<object>(),
                outputMappings = Array.Empty<object>(),
                outcomeMappings = Array.Empty<object>()
            }),
            SourceKind = "Configuration",
            SourceId = "migrated-activities",
            Hash = "source-content-" + versionId,
            // Schema 1 Graph content has exactly the one public outcome "done".
            DesignFacets = [new("elsa.outcomes", "1", JsonSerializer.SerializeToElement(new { ports = new[] { new { referenceKey = "done", name = "Done", type = "outcome" } } }))]
        };

        await using var services = DesignServices(scope);
        await using var serviceScope = services.CreateAsyncScope();
        var structures = services.GetRequiredService<IActivityStructureService>();
        var provider = new GraphActivityProvider(structures, new ActivityContractAuthoringValidator(new NoContractTypes()));
        var compiler = new ActivityTemplateCompiler(
            new ActivityTemplateProviderCompilerRegistry([provider]),
            new ActivityTemplateDependencyDiscovererRegistry([provider]),
            scope.DesignStores,
            scope.DesignStores,
            scope.Templates,
            new AcceptAllActivityTemplateAdmissionPolicy(),
            TimeProvider.System,
            [provider],
            serviceScope.ServiceProvider.GetRequiredService<IActivityDataSelectionAnalyzer>(),
            structures);
        return await new SourceOwnedActivityVersionPublisher(
            scope.SourceCommand,
            scope.DesignStores,
            ReconcilerColdStartRace.CreateNodeCompiler(),
            TimeProvider.System,
            NullLogger<SourceOwnedActivityVersionPublisher>.Instance,
            [provider],
            compiler,
            new AcceptingValidator(),
            readiness: new AlwaysReady()).PublishAsync(definition, version);
    }

    private static ServiceProvider DesignServices(ActivityPublicationScope scope)
    {
        var services = SerializationServices.Compose();
        new EventsFeature().ConfigureServices(services);
        new WorkflowDesignValidationsFeature().ConfigureServices(services);
        services.AddSingleton<IPersistenceAccessContextAccessor>(Access);
        services.AddSingleton<IActivityStructureService>(new DefaultActivityStructureService([]));
        services.AddSingleton<IActivityDefinitionLookup>(new ActivityDefinitionLookup(scope.DesignStores, scope.DesignStores));
        services.AddSingleton<IActivityDefinitionVersionStore>(scope.DesignStores);
        services.AddSingleton<IActivityDefinitionVersionPublicationStore>(scope.DesignStores);
        return services.BuildServiceProvider();
    }

    /// <summary>Accepts the draft shape; the Graph provider and the template compiler are the gates under test.</summary>
    private sealed class AcceptingValidator : IActivityDraftValidator
    {
        public ValueTask<ActivityDraftValidation> ValidateAsync(ActivityDraftValidationRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ActivityDraftValidation(request.DraftId, request.Revision, true, DateTimeOffset.UnixEpoch, []));
    }

    /// <summary>These tests install no runtime activities, so readiness would refuse every graph.</summary>
    private sealed class AlwaysReady : IActivityPublicationReadiness
    {
        public IReadOnlyList<PublicationCapabilityReadiness> StorageReadiness(IEnumerable<RuntimeStorageDriverRequirement> requirements) => [];
        public IReadOnlyList<PublicationCapabilityReadiness> RuntimeReadiness(IEnumerable<RuntimeRequirement> requirements) => [];
        public IEnumerable<ActivityDiagnostic> ReadinessDiagnostics(ActivityDiagnosticSubject subject, IEnumerable<RuntimeRequirement> runtime, IEnumerable<RuntimeStorageDriverRequirement> storage) => [];
        public string Fingerprint(string artifactHash, IEnumerable<RuntimeRequirement> runtime, IEnumerable<RuntimeStorageDriverRequirement> storage) => artifactHash;
    }

    /// <summary>The composites have no public inputs or outputs.</summary>
    private sealed class NoContractTypes : IActivityContractCapabilityCatalog
    {
        public IReadOnlyCollection<ActivityContractTypeCapability> Types => [];
    }
}
