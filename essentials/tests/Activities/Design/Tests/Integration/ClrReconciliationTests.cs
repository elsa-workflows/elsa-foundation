using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Reconciliation.Clr;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Reconciliation.Options;
using Elsa.Activities.Design.Tests.ClrFixture;
using Elsa.Activities.Http.Activities;
using Elsa.Primitives.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using SwitchActivity = Elsa.Activities.Switch.Activities.Switch;

namespace Elsa.Activities.Design.Tests.Integration;

/// <summary>
/// Independent end-to-end test of CLR reconciliation. Drives the real <see cref="ClrActivityReconciliationSource"/>
/// (with the real scanner + version resolver), the real <see cref="CollectActivityVersions"/>,
/// and the real <see cref="ActivityVersionReconciler"/> against an in-memory catalog. The fixture
/// assembly is versioned <c>2.1.0</c> and contains one un-annotated activity (→ assembly version) and
/// one <c>[Version("3.0.0")]</c> activity (override wins).
/// </summary>
public sealed class ClrReconciliationTests
{
    [Fact]
    public async Task FolderSource_ReconcilesAuthorControlledVersions_AndIsIdempotent()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);
        var store = new InMemoryReconcilerHarness.CatalogStore();
        var reconciler = InMemoryReconcilerHarness.BuildReconciler(store, FolderSource(folder.Path));

        await reconciler.Reconcile(CancellationToken.None);

        Assert.Equal("2.1.0", VersionFor<UnannotatedFixtureActivity>(store));
        Assert.Equal("3.0.0", VersionFor<VersionedFixtureActivity>(store));
        // Inherited [Version] on a base class is honoured (issue #417 item 3): no own [Version], so 4.0.0
        // comes from VersionedBaseActivity rather than the assembly's 2.1.0.
        Assert.Equal("4.0.0", VersionFor<InheritedVersionFixtureActivity>(store));
        // The fixture assembly carries twenty-one concrete activities, including the typed result fixture,
        // the C# required-member fixture, the display-name fixture, three input-options fixtures, two
        // outcome-attribute fixtures, the secret binding declaration pair, the sensitivity declaration fixture, the JSON-default fixture
        // and the closed generic subclass (abstract bases, the abstract invalid credential fixtures and the
        // open generic fixtures are excluded).
        Assert.Equal(25, store.Versions.Count);

        // Re-run: same content + same versions → zero new rows (idempotency, DuplicateHandling.Skip).
        var idsBeforeRerun = store.Versions.Select(v => v.Id).OrderBy(id => id).ToArray();
        await reconciler.Reconcile(CancellationToken.None);
        Assert.Equal(25, store.Versions.Count);
        Assert.Equal(idsBeforeRerun, store.Versions.Select(v => v.Id).OrderBy(id => id).ToArray());
    }

    [Fact]
    public async Task BumpedVersion_AppendsNewRow_RetainingTheOldOne()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);
        var store = new InMemoryReconcilerHarness.CatalogStore();

        // First pass via the real CLR source persists all twenty-one concrete fixture activities.
        await InMemoryReconcilerHarness.BuildReconciler(store, FolderSource(folder.Path)).Reconcile(CancellationToken.None);
        Assert.Equal(25, store.Versions.Count);

        // Author bumps the versioned activity to 4.0.0 (new content + new version). The reconciler
        // matches the existing definition by ActivityTypeKey and appends the new version row.
        var bumped = StubSource("4.0.0");
        await InMemoryReconcilerHarness.BuildReconciler(store, bumped).Reconcile(CancellationToken.None);

        Assert.Equal(26, store.Versions.Count);
        var versioned = store.Definitions.Single(d => d.ActivityTypeKey == typeof(VersionedFixtureActivity).FullName);
        var versionsForVersioned = store.Versions.Where(v => v.DefinitionId == versioned.Id).Select(v => v.Version).OrderBy(v => v).ToList();
        Assert.Equal(new List<string> { "3.0.0", "4.0.0" }, versionsForVersioned);
    }

    [Fact]
    public async Task Switch_case_outcomes_append_a_version_beside_the_old_catalog_row()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(SwitchActivity).Assembly);
        var source = FolderSource(folder.Path);
        var current = Assert.Single(await source.Read(CancellationToken.None), model => model.ActivityTypeKey == "Elsa.Switch");
        var outcomes = Assert.Single(current.DesignFacets, facet => facet.Kind == "elsa.outcomes");
        var oldPayload = Assert.IsType<JsonObject>(JsonNode.Parse(outcomes.Payload.GetRawText()));
        Assert.True(oldPayload.Remove("dynamicOutcomes"));

        var historical = current with
        {
            Version = "4.1.0",
            DesignFacets = current.DesignFacets.Select(facet => facet == outcomes
                ? new ActivityDesignFacet(facet.Kind, facet.SchemaVersion, JsonSerializer.SerializeToElement(oldPayload))
                : facet).ToArray()
        };

        await AssertRetainsHistoricalVersion(source, historical, current, "4.2.0");
    }

    [Fact]
    public async Task Http_endpoint_defaults_append_a_version_beside_the_old_catalog_row()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(HttpEndpoint).Assembly);
        var source = FolderSource(folder.Path);
        var current = Assert.Single(await source.Read(CancellationToken.None), model => model.ActivityTypeKey == "Elsa.HttpEndpoint");
        var methods = Assert.Single(current.Inputs, input => input.ReferenceKey == nameof(HttpEndpoint.SupportedMethods));
        var canStart = Assert.Single(current.Inputs, input => input.ReferenceKey == nameof(HttpEndpoint.CanStartWorkflow));
        Assert.Equal("GET", methods.DefaultValue!.Value[0].GetString());
        Assert.False(canStart.DefaultValue!.Value.GetBoolean());

        var historical = current with
        {
            Version = "1.2.0",
            Inputs = current.Inputs.Select(input => input == methods || input == canStart
                ? input with { DefaultValue = null, DefaultSyntax = null }
                : input).ToArray()
        };

        await AssertRetainsHistoricalVersion(source, historical, current, "1.3.0");
    }

    [Fact]
    public async Task Bulk_dispatch_retry_policy_appends_a_version_beside_the_old_catalog_row()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(Elsa.Activities.DispatchWorkflow.Runtime.Activities.BulkDispatchWorkflows).Assembly);
        var source = FolderSource(folder.Path);
        var current = Assert.Single(await source.Read(CancellationToken.None), model => model.ActivityTypeKey == "Elsa.BulkDispatchWorkflows");
        var retry = Assert.Single(current.Inputs, input => input.ReferenceKey == "RetryFailedItems");
        Assert.False(retry.DefaultValue!.Value.GetBoolean());

        var historical = current with
        {
            Version = "1.0.0",
            Inputs = current.Inputs.Where(input => input != retry).ToArray()
        };

        await AssertRetainsHistoricalVersion(source, historical, current, "1.1.0");
    }

    private static async Task AssertRetainsHistoricalVersion(
        IActivityReconciliationSource source,
        ActivityVersionReconciliationModel historical,
        ActivityVersionReconciliationModel current,
        string newVersion)
    {
        var store = new InMemoryReconcilerHarness.CatalogStore();
        var legacySource = new InMemoryReconcilerHarness.InMemorySource(source.SourceId, source.SourceKind, historical);
        await InMemoryReconcilerHarness.BuildReconciler(store, legacySource).Reconcile(CancellationToken.None);
        var retained = Assert.Single(store.Versions);
        var oldHash = retained.Hash;

        var currentSource = new InMemoryReconcilerHarness.InMemorySource(source.SourceId, source.SourceKind, current);
        var reconciler = InMemoryReconcilerHarness.BuildReconciler(store, currentSource);
        await reconciler.Reconcile(CancellationToken.None);
        await reconciler.Reconcile(CancellationToken.None);

        Assert.Single(store.Definitions);
        Assert.Equal(2, store.Versions.Count);
        Assert.Same(retained, Assert.Single(store.Versions, version => version.Version == historical.Version));
        Assert.Equal(oldHash, retained.Hash);
        var added = Assert.Single(store.Versions, version => version.Version == newVersion);
        Assert.Equal(retained.DefinitionId, added.DefinitionId);
        Assert.Equal(retained.SourceId, added.SourceId);
        Assert.NotEqual(oldHash, added.Hash);
    }

    [Fact]
    public async Task FolderSource_RebuildsCatalogWithTheSameActivityAndVersionIds()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);
        var firstCatalog = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(firstCatalog, FolderSource(folder.Path)).Reconcile(CancellationToken.None);

        var firstIds = CatalogIds(firstCatalog);
        var versionedDefinitionId = firstCatalog.Definitions.Single(d => d.ActivityTypeKey == typeof(VersionedFixtureActivity).FullName).Id;
        var authoredVersionId = firstCatalog.Versions.Single(v => v.DefinitionId == versionedDefinitionId).Id;
        var rebuiltCatalog = new InMemoryReconcilerHarness.CatalogStore();

        await InMemoryReconcilerHarness.BuildReconciler(rebuiltCatalog, FolderSource(folder.Path)).Reconcile(CancellationToken.None);

        Assert.Equal(firstIds, CatalogIds(rebuiltCatalog));
        Assert.NotNull(rebuiltCatalog.Versions.SingleOrDefault(v => v.Id == authoredVersionId));
    }

    [Fact]
    public async Task Registry_source_reconciles_a_data_activity_without_a_CLR_scan()
    {
        var descriptor = new ActivityDescriptor("Acme.Invoice", "1.2.0", ActivityKind.Leaf,
            [new("amount", "Decimal", Required: true)], [new("invoiceId", "String", "invoiceId")],
            ["Done"], [], null, false, SideEffectProfile.ReplaySafe, false, false, null,
            new("Invoice", "Billing", Icon: "Receipt"));
        var options = Options.Create(new ClrReconciliationOptions { SourceId = "test-registry" });
        var scanner = new ClrAssemblyScanner(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(), NullLogger<ClrAssemblyScanner>.Instance);
        var registry = new ActivityRegistry([], [new TestActivitySource(descriptor)]);
        var source = new ClrActivityReconciliationSource(scanner, new ActivityTypeCategoryResolver(), options, activityRegistry: registry);
        var store = new InMemoryReconcilerHarness.CatalogStore();
        var reconciler = InMemoryReconcilerHarness.BuildReconciler(store, source);

        await reconciler.Reconcile(CancellationToken.None);
        await reconciler.Reconcile(CancellationToken.None);

        var definition = Assert.Single(store.Definitions);
        var version = Assert.Single(store.Versions);
        Assert.Equal(definition.Id, version.DefinitionId);
        Assert.Equal("Acme.Invoice", definition.ActivityTypeKey);
        Assert.Equal("1.2.0", version.Version);
        Assert.Equal("amount", Assert.Single(version.Inputs).ReferenceKey);
        Assert.Equal("invoiceId", Assert.Single(version.Outputs).ReferenceKey);
        Assert.Equal("Receipt", ActivityIconName.ReadFromFacets(version.DesignFacets));
    }

    [Fact]
    public async Task Configured_clr_authority_applies_only_to_the_exact_registration()
    {
        var moved = new ActivityDescriptor("Acme.Invoice", "2.0.0", ActivityKind.Leaf, [], [],
            ["Done"], [], null, false, SideEffectProfile.ReplaySafe, false, false, null, new("Invoice"));
        var scanner = new ClrAssemblyScanner(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(),
            NullLogger<ClrAssemblyScanner>.Instance);
        var registry = new ActivityRegistry([], [
            new TestActivitySource(moved),
            new TestActivitySource(moved with { Version = "2.1.0" }),
            new TestActivitySource(moved with { Type = "Acme.Other" })
        ]);
        var options = Options.Create(new ClrReconciliationOptions
        {
            SourceId = "existing-clr-catalog",
            RegisteredClrVersions = new() { [moved.Type] = moved.Version }
        });
        var source = new ClrActivityReconciliationSource(scanner, new ActivityTypeCategoryResolver(), options, activityRegistry: registry);

        var versions = (await source.Read(CancellationToken.None)).ToArray();
        Assert.Equal("existing-clr-catalog", source.SourceId);
        Assert.Equal(ClrAssemblyScanner.ProviderKey,
            Assert.Single(versions, model => model.ActivityTypeKey == moved.Type && model.Version == moved.Version).ProviderKey);
        Assert.All(versions, model => Assert.Equal(ActivityRegistry.CatalogConsumer, model.ConsumerKey));
        Assert.All(versions.Where(model => model.ActivityTypeKey != moved.Type || model.Version != moved.Version),
            model => Assert.Equal(ActivityRegistry.CatalogConsumer, model.ProviderKey));
    }

    private sealed class TestActivitySource(ActivityDescriptor descriptor) : IActivitySource
    {
        public IEnumerable<ActivityRegistration> Activities() =>
            [new(descriptor, _ => throw new InvalidOperationException("Reconciliation cannot execute an activity."))];
    }

    private static string VersionFor<TActivity>(InMemoryReconcilerHarness.CatalogStore store)
    {
        var definition = store.Definitions.Single(d => d.ActivityTypeKey == typeof(TActivity).FullName);
        return store.Versions.Single(v => v.DefinitionId == definition.Id).Version;
    }

    private static string[] CatalogIds(InMemoryReconcilerHarness.CatalogStore store) =>
        store.Versions
            .Select(v =>
            {
                var definition = store.Definitions.Single(d => d.Id == v.DefinitionId);
                return $"{definition.ActivityTypeKey}:{v.DefinitionId}:{v.Id}:{v.Version}";
            })
            .OrderBy(x => x)
            .ToArray();

    private static ClrActivityReconciliationSource FolderSource(string folderPath)
    {
        var options = Options.Create(new ClrReconciliationOptions { FolderPath = folderPath });
        var scanner = new ClrAssemblyScanner(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(), NullLogger<ClrAssemblyScanner>.Instance);
        return new ClrActivityReconciliationSource(scanner, new ActivityTypeCategoryResolver(), options);
    }

    private static InMemoryReconcilerHarness.InMemorySource StubSource(string version) =>
        new InMemoryReconcilerHarness.InMemorySource(
            "stub",
            "CLR",
            new ActivityVersionReconciliationModel(
                Id: null,
                Version: version,
                ActivityTypeKey: typeof(VersionedFixtureActivity).FullName!,
                DisplayName: null,
                Category: null,
                Description: null,
                ProviderKey: "elsa.clr-activity",
                ProviderSchemaVersion: "1",
                ConsumerKey: "elsa.clr-activity",
                ConsumerSchemaVersion: "1",
                Descriptor: new ClrActivityDescriptor(TypeAliasConvention.CanonicalAlias(typeof(VersionedFixtureActivity))),
                Inputs: [],
                Outputs: [],
                DesignFacets: []));

    private sealed class TempAssemblyFolder : IDisposable
    {
        public string Path { get; }

        private TempAssemblyFolder(string path) => Path = path;

        public static TempAssemblyFolder WithCopyOf(Assembly assembly)
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "clr-recon-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var source = assembly.Location;
            File.Copy(source, System.IO.Path.Combine(dir, System.IO.Path.GetFileName(source)), overwrite: true);
            return new TempAssemblyFolder(dir);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup.
            }
        }
    }
}
