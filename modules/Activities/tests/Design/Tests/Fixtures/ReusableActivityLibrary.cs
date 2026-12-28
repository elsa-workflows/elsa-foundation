using Elsa.Activities.Design.Api.Contracts;
using System.Text.Json;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Serialization.Testing;

namespace Elsa.Activities.Design.Tests.Fixtures;

/// <summary>Published activity versions in memory, for tests that take them to another host.</summary>
internal sealed class ReusableActivityLibrary : IActivityDefinitionVersionStore
{
    public static readonly IPayloadSerializer Serializer = SerializationServices.PayloadSerializer();

    private readonly Dictionary<string, ActivityDefinitionVersion> _versions = new(StringComparer.Ordinal);

    public InMemoryReusableActivityStores Stores { get; } = new();

    /// <param name="publications">Where the exporter finds the publications.</param>
    public ActivityCatalogExporter Exporter(IActivityDefinitionVersionPublicationStore publications, bool canReadPayload = true) =>
        new(Stores, this, publications, Stores, new Caller(canReadPayload), Serializer);

    public void Add(
        string name,
        string? tenantId = "tenant-a",
        ActivityDefinitionVersionResolutionKind resolution = ActivityDefinitionVersionResolutionKind.ReusableTemplateBoundary,
        ActivityDefinitionVersionLifecycle lifecycle = ActivityDefinitionVersionLifecycle.Active)
    {
        var definition = new ActivityDefinition
        {
            Id = $"definition-{name}",
            TenantId = tenantId,
            ActivityTypeKey = $"elsa.user.{name}",
            DisplayName = $"{name} name",
            Category = "Greetings",
            Description = $"{name} description"
        };
        Stores.SeedDefinition(definition);
        Stores.SeedPublication(new()
        {
            Id = $"publication-{name}",
            TenantId = tenantId,
            DefinitionVersionId = name,
            DefinitionId = definition.Id,
            ActivityTypeKey = definition.ActivityTypeKey,
            Version = "1.0.0",
            ResolutionKind = resolution,
            Contract = new("1", [], [], []),
            Provider = new("elsa.activity-graph", "1", JsonSerializer.SerializeToElement(new { graph = name })),
            TemplateId = $"template-{name}",
            TemplateHash = $"sha256-{name}",
            SourceReferenceId = $"source-{name}",
            ProviderFingerprint = "provider/1",
            DirectDependencyCount = 0,
            ClosedTemplateCount = 1,
            RuntimeRequirements = [],
            Lifecycle = lifecycle
        }, new() { Id = $"layout-{name}", TenantId = tenantId, DefinitionVersionId = name });
        _versions[name] = new("1.0.0", definition.Id)
        {
            Id = name,
            TenantId = tenantId,
            ProviderKey = "elsa.activity-graph",
            ProviderSchemaVersion = "1",
            ConsumerKey = "graph-consumer",
            ConsumerSchemaVersion = "2",
            DescriptorPayload = JsonSerializer.SerializeToElement(new { compiled = true }),
            Inputs = [new("name", "Name", new TypeReference("String"), "acme.driver", "Name", null, false)],
            DesignFacets = [new("elsa.outcomes", "1", JsonSerializer.SerializeToElement(new { ports = new[] { new { name = "Done" } } }))]
        };
    }

    public void Use(string owner, string dependency) => Stores.SeedDependency(new()
    {
        Id = $"edge-{owner}-{dependency}",
        TenantId = "tenant-a",
        OwnerVersionId = owner,
        OwnerTemplateHash = $"sha256-{owner}",
        DependencyVersionId = dependency,
        DependencyTemplateHash = $"sha256-{dependency}",
        OccurrenceId = dependency
    });

    public Task<ActivityDefinitionVersion> GetAsync(string versionId, CancellationToken cancellationToken = default) => Task.FromResult(_versions[versionId]);
    public Task<ActivityDefinitionVersion> GetWithDefinitionAsync(string versionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<ActivityDefinitionVersion?> FindByDefinitionAndSortKeyAsync(string definitionId, string semVerSortKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<ActivityDefinitionVersion>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<ActivityDefinitionVersion>> ListByDefinitionIdsAsync(IEnumerable<string> definitionIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<ActivityDefinitionVersion>> ListAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

    private sealed class Caller(bool canReadPayload) : IActivityAuthoringContextAsync
    {
        public string? TenantId => "tenant-a";
        public string ActorId => "author";
        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult("profile");
        public ValueTask<bool> CanAuthorProviderAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
        public ValueTask<bool> CanReadProviderPayloadAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult(canReadPayload);
        public ValueTask<bool> CanManageActivityDefinitionsAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
    }
}
