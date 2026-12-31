using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Design.Tests.Fixtures;
using Elsa.Activities.Http.Receiving;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Activities.Design.Tests.Integration;

/// <summary>The installed activities, reconciled by the real reconciler into an in-memory catalog.</summary>
public sealed class ClrReconciliationTests
{
    [Fact]
    public async Task Installed_activities_are_added_once_with_ids_that_a_rebuilt_catalog_gets_again()
    {
        await using var catalog = RegisteredCatalog.Create(services => services.AddActivity<VersionedActivity>().AddActivity<PresentationActivity>());
        var store = new InMemoryReconcilerHarness.CatalogStore();
        var reconciler = InMemoryReconcilerHarness.BuildReconciler(store, catalog.Source);

        await reconciler.Reconcile(CancellationToken.None);
        var ids = CatalogIds(store);
        await reconciler.Reconcile(CancellationToken.None);
        var rebuilt = new InMemoryReconcilerHarness.CatalogStore();
        await InMemoryReconcilerHarness.BuildReconciler(rebuilt, catalog.Source).Reconcile(CancellationToken.None);

        Assert.Equal(2, ids.Length);
        Assert.Equal(ids, CatalogIds(store));
        Assert.Equal(ids, CatalogIds(rebuilt));
    }

    [Fact]
    public async Task A_new_version_is_added_beside_the_old_one()
    {
        await using var catalog = RegisteredCatalog.Create(services => services.AddActivity<VersionedActivity>());
        var current = Assert.Single(await catalog.Source.Read(CancellationToken.None));

        await AssertRetainsHistoricalVersion(catalog.Source, current, current with { Version = "3.1.0", Descriptor = new { type = "Changed" } }, "3.1.0");
    }

    [Fact]
    public async Task Http_endpoint_defaults_append_a_version_beside_the_old_catalog_row()
    {
        await using var catalog = RegisteredCatalog.Create(services => services.AddActivity<HttpEndpoint>());
        var source = catalog.Source;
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

        await AssertRetainsHistoricalVersion(source, historical, current, current.Version);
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
    public async Task Registry_source_reconciles_a_data_activity()
    {
        var descriptor = new ActivityDescriptor("Acme.Invoice", "1.2.0", ActivityKind.Leaf,
            [new("amount", "Decimal", Required: true)], [new("invoiceId", "String", "invoiceId")],
            ["Done"], [], null, false, SideEffectProfile.ReplaySafe, false, false, null,
            new("Invoice", "Billing", Icon: "Receipt"));
        var options = Options.Create(new ClrReconciliationOptions { SourceId = "test-registry" });
        var registry = new ActivityRegistry([], [new TestActivitySource(descriptor)]);
        var source = new ClrActivityReconciliationSource(options, registry);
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

    private sealed class TestActivitySource(ActivityDescriptor descriptor) : IActivitySource
    {
        public IEnumerable<ActivityRegistration> Activities() =>
            [new(descriptor, (_, _) => throw new InvalidOperationException("Reconciliation cannot execute an activity."))];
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
}
