using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Http.Activities;
using Elsa.Serialization.Core;
using Elsa.Serialization.Testing;
using Xunit;
using LegacyContracts = Elsa.Activities.Runtime.Core.Contracts;
using LegacyModels = Elsa.Activities.Runtime.Core.Models;

namespace Elsa.Activities.Design.Api.Tests;

/// <summary>
/// The authoring catalog and compiled nodes expose the same declared activity keys.
/// </summary>
public sealed class ActivityAuthoringCatalogRuntimeTypeTests
{
    private const string HttpEndpointKey = "Elsa.HttpEndpoint";

    [Fact]
    public async Task Catalog_exposes_the_declared_catalog_and_runtime_type()
    {
        var view = await ListAsync(HttpEndpointKey, RegistryWith(typeof(HttpEndpoint)));

        var descriptor = Assert.Single(view.Activities, activity => activity.ActivityTypeKey == HttpEndpointKey);
        Assert.Equal(HttpEndpoint.ActivityType, descriptor.RuntimeActivityType);
    }

    [Fact]
    public async Task Catalog_exposes_the_declaration_from_the_activity_attribute()
    {
        const string key = "Elsa.SendHttpRequest";
        var view = await ListAsync(key, RegistryWith(typeof(SendHttpRequest)));

        var descriptor = Assert.Single(view.Activities, activity => activity.ActivityTypeKey == key);
        Assert.Equal(key, descriptor.RuntimeActivityType);
    }

    [Fact]
    public async Task Catalog_leaves_runtime_type_null_when_no_registry_is_available()
    {
        var view = await ListAsync(HttpEndpointKey, typeRegistry: null);

        var descriptor = Assert.Single(view.Activities, activity => activity.ActivityTypeKey == HttpEndpointKey);
        Assert.Null(descriptor.RuntimeActivityType);
    }

    // #6707: a client typing a value read from an activity's whole result (`$result`) needs the type publication pins for it.
    [Theory]
    // An object result is pinned as Any: Object reads as Any (spec 1228 FR-018).
    [InlineData(typeof(ObjectResultActivity), "Any", "Single")]
    [InlineData(typeof(ListResultActivity), "Int32", "List")]
    public async Task Catalog_exposes_the_whole_result_type_publication_pins(Type activityType, string alias, string collectionKind)
    {
        var view = await ListAsync(activityType.FullName!, RegistryWith(activityType));

        var descriptor = Assert.Single(view.Activities, activity => activity.ActivityTypeKey == activityType.FullName);
        Assert.Equal(new ActivityTypeReferenceView(alias, collectionKind), descriptor.Result);
    }

    [Fact]
    public async Task Catalog_leaves_the_result_type_null_for_an_activity_without_a_result_or_a_registry()
    {
        var withoutResult = await ListAsync(typeof(NoResultActivity).FullName!, RegistryWith(typeof(NoResultActivity)));
        Assert.Null(Assert.Single(withoutResult.Activities, activity => activity.ActivityTypeKey == typeof(NoResultActivity).FullName).Result);

        var unknown = await ListAsync(typeof(ObjectResultActivity).FullName!, typeRegistry: null);
        Assert.Null(Assert.Single(unknown.Activities, activity => activity.ActivityTypeKey == typeof(ObjectResultActivity).FullName).Result);
    }

    public sealed class ObjectResultActivity : LegacyModels.Activity<object?>
    {
        protected override ValueTask<LegacyModels.ActivityTransition<object?>> ExecuteAsync(LegacyModels.ActivityExecutionContext context) => throw new NotSupportedException();
    }

    public sealed class ListResultActivity : LegacyModels.Activity<List<int>>
    {
        protected override ValueTask<LegacyModels.ActivityTransition<List<int>>> ExecuteAsync(LegacyModels.ActivityExecutionContext context) => throw new NotSupportedException();
    }

    public sealed class NoResultActivity : LegacyContracts.IActivity
    {
        public ValueTask<LegacyModels.ActivityTransition> ExecuteAsync(LegacyModels.ActivityExecutionContext context) => throw new NotSupportedException();
    }

    // Mirror the production identity for declared CLR activities and seed helper types for the result tests.
    private static IWellKnownTypeRegistry RegistryWith(params Type[] types)
    {
        var registry = SerializationServices.TypeRegistry();
        foreach (var type in types)
            registry.RegisterType(type, Elsa.Activities.Runtime.Core.Attributes.ActivityTypeMetadata.GetDeclaredActivityType(type) ?? type.FullName!);
        return registry;
    }

    private static Task<ActivityAuthoringCatalogView> ListAsync(string activityTypeKey, IWellKnownTypeRegistry? typeRegistry = null)
    {
        var definition = new ActivityDefinition
        {
            Id = $"def-{activityTypeKey}",
            ActivityTypeKey = activityTypeKey,
            Category = "Http",
            DisplayName = activityTypeKey,
        };
        var version = new ActivityDefinitionVersion("1.0.0", definition.Id)
        {
            Id = $"ver-{activityTypeKey}",
            ConsumerKey = "elsa.clr-activity",
            SourceKind = "CLR",
            SourceId = "Elsa.Activities.Http.dll",
        };

        return CatalogReaderFixture.ListAsync(
            [definition],
            [version],
            new NoFeatureAttribution(),
            typeRegistry: typeRegistry);
    }

    private sealed class NoFeatureAttribution : Elsa.Activities.Design.Api.Contracts.IActivityFeatureAttributionResolver
    {
        public ValueTask<string?> ResolveProvidingFeatureAsync(string activityTypeKey, CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(null);
    }
}
