using System.Text.Json;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Design.Reconciliation.Json.Services;
using Elsa.Activities.Design.Tests.Fixtures;
using Elsa.Primitives.Diagnostics;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Serialization.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Activities.Design.Tests;

/// <summary>What Studio downloads is what a host's JSON activity catalog reads.</summary>
public sealed class ActivityCatalogExporterTests
{
    private static readonly IPayloadSerializer Serializer = SerializationServices.PayloadSerializer();

    private readonly Library _library = new();

    [Fact]
    public async Task An_exported_version_is_read_back_by_the_JSON_catalog_with_its_published_content()
    {
        _library.Add("greet");

        var entry = Assert.Single(await ExportAndReadAsync("greet"));

        Assert.Equal(("elsa.user.greet", "1.0.0"), (entry.ActivityTypeKey, entry.Version));
        Assert.Equal(("greet name", "Greetings", "greet description"), (entry.DisplayName, entry.Category, entry.Description));
        Assert.Equal(("elsa.activity-graph", "1", "graph-consumer", "2"), (entry.ProviderKey, entry.ProviderSchemaVersion, entry.ConsumerKey, entry.ConsumerSchemaVersion));
        Assert.Equal("greet", Assert.IsType<JsonElement>(entry.Descriptor).GetProperty("graph").GetString());
        var input = Assert.Single(entry.Inputs);
        Assert.Equal(("name", "acme.driver"), (input.ReferenceKey, input.StorageDriverType));
        Assert.Equal("elsa.outcomes", Assert.Single(entry.DesignFacets).Kind);
    }

    [Fact]
    public async Task Every_reusable_activity_it_uses_comes_along_once_and_before_its_user()
    {
        _library.Add("root");
        _library.Add("left");
        _library.Add("right");
        _library.Add("shared");
        _library.Use("root", "left");
        _library.Use("root", "right");
        _library.Use("left", "shared");
        _library.Use("right", "shared");

        var entries = await ExportAndReadAsync("root");

        Assert.Equal(
            ["elsa.user.shared", "elsa.user.left", "elsa.user.right", "elsa.user.root"],
            entries.Select(entry => entry.ActivityTypeKey));
    }

    [Fact]
    public async Task An_activity_from_a_package_is_left_out_because_the_other_host_installs_the_package()
    {
        _library.Add("root");
        _library.Add("packaged", resolution: ActivityDefinitionVersionResolutionKind.AuthorableActivity);
        _library.Use("root", "packaged");

        Assert.Equal("elsa.user.root", Assert.Single(await ExportAndReadAsync("root")).ActivityTypeKey);

        var refused = await Assert.ThrowsAsync<ActivityAuthoringException>(() => ExportAndReadAsync("packaged"));
        Assert.Equal((409, "activity.version.export-packaged"), (refused.StatusCode, refused.ErrorCode));
        Assert.Contains("package", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_revoked_version_is_refused_also_when_another_activity_uses_it()
    {
        _library.Add("root");
        _library.Add("revoked", lifecycle: ActivityDefinitionVersionLifecycle.Revoked);
        _library.Use("root", "revoked");

        var refused = await Assert.ThrowsAsync<ActivityAuthoringException>(() => ExportAndReadAsync("root"));

        Assert.Equal((409, "activity.version.export-revoked"), (refused.StatusCode, refused.ErrorCode));
        Assert.Contains("'elsa.user.revoked' 1.0.0", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_version_and_one_of_another_tenant_are_not_found()
    {
        _library.Add("foreign", tenantId: "tenant-b");

        foreach (var id in new[] { "missing", "foreign" })
        {
            var refused = await Assert.ThrowsAsync<ActivityAuthoringException>(() => ExportAndReadAsync(id));
            Assert.Equal((404, "activity.version.not-found"), (refused.StatusCode, refused.ErrorCode));
        }
    }

    [Fact]
    public async Task A_caller_who_may_not_read_the_content_gets_no_file()
    {
        _library.Add("greet");

        var refused = await Assert.ThrowsAsync<ActivityAuthoringException>(() => ExportAndReadAsync("greet", canReadPayload: false));

        Assert.Equal((403, ActivityErrorCodes.AuthorizationDenied), (refused.StatusCode, refused.ErrorCode));
    }

    /// <summary>Exports, saves the response as a file, and reads the file as a host does.</summary>
    private async Task<IReadOnlyList<ActivityVersionReconciliationModel>> ExportAndReadAsync(string versionId, bool canReadPayload = true)
    {
        IActivityCatalogExporter exporter = new ActivityCatalogExporter(
            _library.Stores, _library, _library.Stores, _library.Stores, new Caller(canReadPayload), Serializer);
        var exported = await exporter.ExportAsync(new ExportReusableActivityVersion(versionId), CancellationToken.None);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, exported.GetRawText());
            return new JsonActivityCatalogReader(Serializer, NullLogger<JsonActivityCatalogReader>.Instance).Read(file, CancellationToken.None);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private sealed class Library : IActivityDefinitionVersionStore
    {
        private readonly Dictionary<string, ActivityDefinitionVersion> _versions = new(StringComparer.Ordinal);

        public InMemoryReusableActivityStores Stores { get; } = new();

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
    }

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
