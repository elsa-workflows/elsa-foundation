using CShells.Features;
using Elsa.Activities.Design.Api.Services;
using Elsa.Testing;
using Xunit;

namespace Elsa.Activities.Design.Api.Tests;

/// <summary>
/// Unit tests for <see cref="ActivityFeatureAttributionResolver"/>: activity class → assembly →
/// providing shell feature (runtime feature catalog). An unresolvable step degrades to null attribution.
/// </summary>
public sealed class ActivityFeatureAttributionResolverTests
{
    [Fact]
    public async Task Resolves_the_feature_whose_startup_type_shares_the_activity_types_assembly()
    {
        // FixtureActivity and FixtureFeature live in this test assembly, so the feature owns the activity.
        var resolver = new ActivityFeatureAttributionResolver(
            CatalogWith(new ShellFeatureDescriptor("AcmeActivities") { StartupType = typeof(FixtureFeature) }));

        var featureId = await resolver.ResolveProvidingFeatureAsync(typeof(FixtureActivity), CancellationToken.None);

        Assert.Equal("AcmeActivities", featureId);
    }

    [Fact]
    public async Task A_missing_feature_catalog_degrades_to_null_attribution()
    {
        var resolver = new ActivityFeatureAttributionResolver();

        Assert.Null(await resolver.ResolveProvidingFeatureAsync(typeof(FixtureActivity), CancellationToken.None));
    }

    [Fact]
    public async Task No_feature_in_the_types_assembly_resolves_to_null()
    {
        // The only descriptor's startup type lives in the framework assembly, not this test assembly.
        var resolver = new ActivityFeatureAttributionResolver(
            CatalogWith(new ShellFeatureDescriptor("SomewhereElse") { StartupType = typeof(string) }));

        Assert.Null(await resolver.ResolveProvidingFeatureAsync(typeof(FixtureActivity), CancellationToken.None));
    }

    [Fact]
    public async Task Descriptors_without_a_startup_type_are_skipped()
    {
        var resolver = new ActivityFeatureAttributionResolver(
            CatalogWith(new ShellFeatureDescriptor("NoStartupType")));

        Assert.Null(await resolver.ResolveProvidingFeatureAsync(typeof(FixtureActivity), CancellationToken.None));
    }

    [Fact]
    public async Task Multiple_features_in_one_assembly_deterministically_attribute_to_the_first_ordinal_id()
    {
        var resolver = new ActivityFeatureAttributionResolver(
            CatalogWith(
                new ShellFeatureDescriptor("ZuluFeature") { StartupType = typeof(FixtureFeature) },
                new ShellFeatureDescriptor("AlphaFeature") { StartupType = typeof(SecondFixtureFeature) }));

        Assert.Equal("AlphaFeature", await resolver.ResolveProvidingFeatureAsync(typeof(FixtureActivity), CancellationToken.None));
    }

    private static IRuntimeFeatureCatalog CatalogWith(params ShellFeatureDescriptor[] descriptors) =>
        new FakeRuntimeFeatureCatalog(descriptors);

    private sealed class FixtureActivity;

    private sealed class FixtureFeature;

    private sealed class SecondFixtureFeature;
}
