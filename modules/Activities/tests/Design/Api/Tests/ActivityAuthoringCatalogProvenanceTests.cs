using Elsa.Activities.Design.Api.Contracts;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Design.Api.Tests;

/// <summary>
/// #1164: the authoring catalog exposes provenance per persisted entry — the version's persisted
/// SourceKind/SourceId plus, for registered activities only, the shell feature id that provides
/// it. Other rows keep source provenance with a null feature id; built-in
/// engine-intrinsic entries carry no provenance at all.
/// </summary>
public sealed class ActivityAuthoringCatalogProvenanceTests
{
    private const string RegisteredActivityTypeKey = "Acme.SendRequest";
    private const string GraphActivityTypeKey = "acme.approvals.request";

    [Fact]
    public async Task Persisted_registered_row_carries_source_provenance_and_the_providing_feature_id()
    {
        var view = await ListAsync(new RecordingResolver("ActivitiesAcme"));

        var descriptor = Assert.Single(view.Activities, activity => activity.ActivityTypeKey == RegisteredActivityTypeKey);
        Assert.NotNull(descriptor.Provenance);
        Assert.Equal("CLR", descriptor.Provenance!.SourceKind);
        Assert.Equal("Acme.Activities.dll", descriptor.Provenance.SourceId);
        Assert.Equal("ActivitiesAcme", descriptor.Provenance.FeatureId);
    }

    [Fact]
    public async Task Persisted_graph_row_keeps_source_provenance_with_a_null_feature_id()
    {
        var resolver = new RecordingResolver("ActivitiesAcme");

        var view = await ListAsync(resolver);

        var descriptor = Assert.Single(view.Activities, activity => activity.ActivityTypeKey == GraphActivityTypeKey);
        Assert.NotNull(descriptor.Provenance);
        Assert.Equal("Json", descriptor.Provenance!.SourceKind);
        Assert.Equal("catalog/approvals.json", descriptor.Provenance.SourceId);
        Assert.Null(descriptor.Provenance.FeatureId);
        Assert.Equal([typeof(SendRequest)], resolver.ResolvedTypes);
    }

    [Fact]
    public async Task An_activity_from_a_source_is_provided_by_the_feature_of_its_source()
    {
        var resolver = new RecordingResolver("ActivitiesAcme");

        var view = await ListAsync(resolver, module => module.AddActivitySource<Requests>());

        Assert.Equal("ActivitiesAcme", Assert.Single(view.Activities, activity => activity.ActivityTypeKey == RegisteredActivityTypeKey).Provenance!.FeatureId);
        Assert.Equal([typeof(Requests)], resolver.ResolvedTypes);
    }

    [Fact]
    public async Task Built_in_intrinsic_rows_carry_no_provenance()
    {
        var view = await ListAsync(new RecordingResolver("ActivitiesAcme"));

        var intrinsics = view.Activities.Where(activity => activity.Intrinsic is not null).ToArray();
        Assert.NotEmpty(intrinsics);
        Assert.All(intrinsics, activity => Assert.Null(activity.Provenance));
    }

    private static async Task<ActivityAuthoringCatalogView> ListAsync(IActivityFeatureAttributionResolver resolver, Action<IServiceCollection>? install = null)
    {
        var registeredDefinition = new ActivityDefinition
        {
            Id = "def-registered",
            ActivityTypeKey = RegisteredActivityTypeKey,
            Category = "Acme",
            DisplayName = "Send Request",
        };
        var graphDefinition = new ActivityDefinition
        {
            Id = "def-graph",
            ActivityTypeKey = GraphActivityTypeKey,
            Category = "Acme",
            DisplayName = "Approval Request",
        };
        var registeredVersion = new ActivityDefinitionVersion("1.0.0", registeredDefinition.Id)
        {
            Id = "ver-registered",
            ConsumerKey = ActivityRegistry.CatalogConsumer,
            SourceKind = "CLR",
            SourceId = "Acme.Activities.dll",
        };
        var graphVersion = new ActivityDefinitionVersion("1.0.0", graphDefinition.Id)
        {
            Id = "ver-graph",
            ConsumerKey = "elsa.graph-activity",
            SourceKind = "Json",
            SourceId = "catalog/approvals.json",
        };

        var services = new ServiceCollection();
        (install ?? (module => module.AddActivity<SendRequest>()))(services);
        await using var module = services.BuildServiceProvider();
        return await CatalogReaderFixture.ListAsync([registeredDefinition, graphDefinition], [registeredVersion, graphVersion], resolver,
            activityRegistry: module.GetRequiredService<IActivityRegistry>());
    }

    [Activity(RegisteredActivityTypeKey)]
    [Version("1.0.0")]
    private sealed class SendRequest : Activity<ActivityUnit>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
    }

    private sealed class Requests : IActivitySource
    {
        public IEnumerable<ActivityRegistration> Activities() =>
        [
            new(new(RegisteredActivityTypeKey, "1.0.0", ActivityKind.Leaf, [], [], ["Done"], [], null, false, SideEffectProfile.External,
                false, false, null, new("Send Request")), (_, _) => throw new NotSupportedException())
        ];
    }

    private sealed class RecordingResolver(string featureId) : IActivityFeatureAttributionResolver
    {
        public List<Type> ResolvedTypes { get; } = [];

        public ValueTask<string?> ResolveProvidingFeatureAsync(Type activityType, CancellationToken cancellationToken)
        {
            ResolvedTypes.Add(activityType);
            return ValueTask.FromResult<string?>(featureId);
        }
    }
}
