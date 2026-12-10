using Elsa.Activities.Design.Api;
using Elsa.Activities.Design.Api.Authorization;
using Elsa.Activities.Design.Api.Contracts;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Primitives.Models;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Testing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Elsa.Activities.Design.Api.Tests;

/// <summary>RED contract for the unified, persisted, availability-aware authoring catalog.</summary>
public sealed class ActivityAuthoringCatalogTests
{
    private const string CatalogRoute = "/design/activities/catalog";
    private const string DeclaredActivityTypeKey = "Acme.Activities.CallService";

    [Fact]
    public async Task Catalog_reports_the_module_refusal_for_the_registered_activity_version()
    {
        const string key = "Acme.WaitForApproval";
        const string reason = "This host needs an approval runtime.";
        var definition = new ActivityDefinition { Id = "approval-definition", ActivityTypeKey = key };
        var version = new ActivityDefinitionVersion("1.0.0", definition.Id) { Id = "approval-version" };
        var descriptor = new ActivityDescriptor(key, "1.2.0", ActivityKind.Waiting, [], [], ["Done"], [], null, false,
            SideEffectProfile.ReplaySafe, false, false, null, new("Wait for approval"));
        var registry = new ActivityRegistry([new ActivityRegistration(descriptor,
            _ => throw new InvalidOperationException("Catalog reads never create activities."), reason)]);

        var addable = await CatalogReaderFixture.ListAsync([definition], [version], activityRegistry: registry);
        Assert.DoesNotContain(addable.Activities, activity => activity.ActivityTypeKey == key);

        var all = await CatalogReaderFixture.ListAsync([definition], [version], includeUnavailable: true, activityRegistry: registry);
        var unavailable = Assert.Single(all.Activities, activity => activity.ActivityTypeKey == key);
        Assert.False(unavailable.Available);
        Assert.Equal(reason, unavailable.AvailabilityReason);
    }

    [Fact]
    public async Task A_removed_registry_source_is_unavailable_even_when_the_version_row_remains()
    {
        const string key = "Acme.Invoice";
        var definition = new ActivityDefinition { Id = "invoice-definition", ActivityTypeKey = key };
        var version = new ActivityDefinitionVersion("1.0.0", definition.Id)
        {
            Id = "invoice-version",
            ConsumerKey = ActivityRegistry.CatalogConsumer
        };
        var registry = new ActivityRegistry([]);

        var addable = await CatalogReaderFixture.ListAsync([definition], [version], activityRegistry: registry);
        var all = await CatalogReaderFixture.ListAsync([definition], [version], includeUnavailable: true, activityRegistry: registry);

        Assert.DoesNotContain(addable.Activities, activity => activity.ActivityTypeKey == key);
        var item = Assert.Single(all.Activities, activity => activity.ActivityTypeKey == key);
        Assert.False(item.Available);
        Assert.Contains("pinned version 1.0.0", item.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalog_wire_preserves_dynamic_outcome_facets_needed_for_connected_authored_actions()
    {
        var definition = new ActivityDefinition { Id = "task-definition", ActivityTypeKey = "Acme.UserTask" };
        var payload = JsonSerializer.SerializeToElement(new { ports = Array.Empty<object>(), dynamicOutcomes = new { kind = "valuePerItem", source = "Actions", unmatched = "Unmatched" } });
        var version = new ActivityDefinitionVersion("1.0.0", definition.Id) { Id = "task-version", ConsumerKey = "elsa.clr-activity", DesignFacets = [new("elsa.outcomes", "1", payload)] };
        var view = await CatalogReaderFixture.ListAsync([definition], [version]);
        var wire = JsonSerializer.SerializeToElement(view, typeof(ActivityAuthoringCatalogView), ActivitiesDesignWire.Context);
        Assert.Equal("Actions", wire.GetProperty("activities")[0].GetProperty("designFacets")[0].GetProperty("payload").GetProperty("dynamicOutcomes").GetProperty("source").GetString());
    }

    [Fact]
    public void Activity_design_owns_one_secured_canonical_authoring_catalog()
    {
        var endpoint = FindCatalogEndpoint();
        var authorization = Assert.Single(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
        var parsed = new PermissionPolicyCodec().Parse(authorization.Policy!);

        Assert.Equal(PermissionPolicyParseStatus.Valid, parsed.Status);
        Assert.Equal([PermissionKey.Normalize(ActivityDesignPermissions.Read)], parsed.Descriptor!.Permissions);
        Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
    }

    [Fact]
    public void Catalog_query_defaults_to_addable_and_supports_privileged_all_mode()
    {
        var request = typeof(ListActivityAuthoringCatalog);
        var availability = request.GetProperty("Availability", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(availability);
        var constructorParameter = Assert.Single(request.GetConstructors().Single().GetParameters(), parameter =>
            StringComparer.OrdinalIgnoreCase.Equals(parameter.Name, "availability"));

        Assert.True(constructorParameter.HasDefaultValue);
        Assert.Equal("Addable", constructorParameter.DefaultValue?.ToString());
        Assert.Equal(new[] { "Addable", "All" }, Enum.GetNames(availability!.PropertyType));
    }

    [Fact]
    public void Catalog_response_is_normalized_for_one_call_editor_bootstrap()
    {
        var response = typeof(ActivityAuthoringCatalogView);
        var activities = response.GetProperty("Activities", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(activities);
        var descriptor = CollectionElementType(activities!.PropertyType);

        AssertProperties(
            descriptor,
            "ActivityVersionId",
            "ActivityTypeKey",
            "Version",
            "DisplayName",
            "Category",
            "Description",
            "ExecutionType",
            "Available",
            "AvailabilityReason",
            "Inputs",
            "Outputs",
            "Ports",
            "ContainerStructure",
            "AuthoringTemplate",
            "Provenance",
            "IconName");

        var provenance = descriptor.GetProperty("Provenance")!.PropertyType;
        AssertProperties(provenance, "SourceKind", "SourceId", "FeatureId");

        var inputDescriptor = CollectionElementType(descriptor.GetProperty("Inputs")!.PropertyType);
        AssertProperties(inputDescriptor, "ReferenceKey", "Name", "Type", "CollectionKind", "IsNullable", "IsSensitive", "IsCredential", "Tier", "ConnectionType", "VariableAccess");
        Assert.Equal(typeof(bool), inputDescriptor.GetProperty("IsNullable")!.PropertyType);
        Assert.Equal(typeof(bool), inputDescriptor.GetProperty("IsSensitive")!.PropertyType);
        Assert.Equal(typeof(bool), inputDescriptor.GetProperty("IsCredential")!.PropertyType);
        Assert.Equal(typeof(string), Nullable.GetUnderlyingType(inputDescriptor.GetProperty("Tier")!.PropertyType) ?? inputDescriptor.GetProperty("Tier")!.PropertyType);
        var inputConstructor = inputDescriptor.GetConstructors().Single();
        Assert.Equal(20, inputConstructor.GetParameters().Length);
        var nullability = Assert.Single(inputConstructor.GetParameters(), parameter =>
            StringComparer.OrdinalIgnoreCase.Equals(parameter.Name, "IsNullable"));
        Assert.False(nullability.HasDefaultValue);
        var tier = Assert.Single(inputConstructor.GetParameters(), parameter =>
            StringComparer.OrdinalIgnoreCase.Equals(parameter.Name, "Tier"));
        Assert.True(tier.HasDefaultValue);
        Assert.Null(tier.DefaultValue);
        Assert.Contains(inputDescriptor.GetMethods(), method =>
            method.Name == "Deconstruct" && method.GetParameters().Length == 20);
        var outputDescriptor = CollectionElementType(descriptor.GetProperty("Outputs")!.PropertyType);
        AssertProperties(outputDescriptor, "Name", "ReferenceKey", "Type", "CollectionKind");
        var portDescriptor = CollectionElementType(descriptor.GetProperty("Ports")!.PropertyType);
        AssertProperties(portDescriptor, "Name", "ReferenceKey", "Type", "IsBrowsable");
    }

    [Fact]
    public async Task A_runtime_exclusion_reason_reaches_the_options_and_the_unavailable_catalog_entry()
    {
        const string key = "Acme.Activities.WaitForApproval";
        var services = new ServiceCollection();
        new ActivitiesDesignApiFeature().ConfigureServices(services);
        services.AddSingleton(new Elsa.Activities.Runtime.Core.Models.RuntimeActivityExclusion("runtime-waits", [key]) { Reason = "This activity waits." });
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Elsa.Activities.Design.Core.Options.ActivityAvailabilityOptions>>();
        var definition = new ActivityDefinition { Id = "def-waits", ActivityTypeKey = key, Category = "Acme", DisplayName = "Wait For Approval" };
        var version = new ActivityDefinitionVersion("1.0.0", definition.Id) { Id = "ver-waits", ConsumerKey = "elsa.clr-activity" };

        var view = await CatalogReaderFixture.ListAsync([definition], [version],
            availabilityEvaluator: new Elsa.Activities.Design.Core.Services.DefaultActivityAvailabilityEvaluator(options.Value), availability: options,
            includeUnavailable: true);

        Assert.Equal("This activity waits.", options.Value.SetReasons["runtime-waits"]);
        var entry = Assert.Single(view.Activities, item => item.ActivityVersionId == "ver-waits");
        Assert.False(entry.Available);
        Assert.Equal("This activity waits.", entry.AvailabilityReason);
    }

    [Fact]
    public async Task Catalog_outputs_expose_their_stable_reference_key()
    {
        var definition = new ActivityDefinition { Id = "def-output", ActivityTypeKey = DeclaredActivityTypeKey, Category = "Acme", DisplayName = "Call Service" };
        var version = new ActivityDefinitionVersion("1.0.0", definition.Id)
        {
            Id = "ver-output",
            ConsumerKey = "elsa.clr-activity",
            Outputs = [new OutputDefinition("sum", "Sum", new TypeReference("Int32"), null, "Sum", null, IsNullable: false)]
        };

        var view = await CatalogReaderFixture.ListAsync([definition], [version]);
        var activity = Assert.Single(view.Activities, item => item.ActivityVersionId == "ver-output");
        var output = Assert.Single(activity.Outputs);
        var wire = JsonNode.Parse(JsonSerializer.Serialize(view,
            ActivitiesDesignWire.Context.GetTypeInfo(typeof(ActivityAuthoringCatalogView))!))!;
        var activityWire = Assert.Single(wire["activities"]!.AsArray(), item => (string?)item!["activityVersionId"] == "ver-output");
        var outputWire = activityWire!["outputs"]![0]!;

        Assert.Equal("Sum", output.Name);
        Assert.Equal("sum", output.ReferenceKey);
        Assert.Equal("Sum", (string?)outputWire["name"]);
        Assert.Equal("sum", (string?)outputWire["referenceKey"]);
    }

    [Fact]
    public async Task Input_sensitivity_is_always_on_the_wire_and_false_where_nothing_is_declared()
    {
        // Studio reads the declaration from the catalog. Both flags are written for every input, false
        // for an undeclared input and for every engine-intrinsic input; a credential input is sensitive too.
        var definition = new ActivityDefinition { Id = "def-declared", ActivityTypeKey = DeclaredActivityTypeKey, Category = "Acme", DisplayName = "Call Service" };
        var version = new ActivityDefinitionVersion("1.0.0", definition.Id)
        {
            Id = "ver-declared",
            ConsumerKey = "elsa.clr-activity",
            Inputs =
            [
                Input("note") with { IsSensitive = true },
                Input("apiKey") with { IsSensitive = true, IsCredential = true },
                Input("token") with { IsCredential = true },
                Input("label")
            ]
        };

        var view = await CatalogReaderFixture.ListAsync([definition], [version], new NoFeatureAttribution());
        var activities = JsonNode.Parse(JsonSerializer.Serialize(view, ActivitiesDesignWire.Context.GetTypeInfo(typeof(ActivityAuthoringCatalogView))!))!["activities"]!.AsArray();

        var declared = activities.Single(activity => (string?)activity!["activityTypeKey"] == DeclaredActivityTypeKey)!["inputs"]!.AsArray()
            .ToDictionary(input => (string)input!["referenceKey"]!, input => Flags(input!), StringComparer.Ordinal);
        Assert.Equal((true, false), declared["note"]);
        Assert.Equal((true, true), declared["apiKey"]);
        Assert.Equal((true, true), declared["token"]);
        Assert.Equal((false, false), declared["label"]);

        var intrinsicInputs = activities.Where(activity => activity!["intrinsic"] is not null).SelectMany(activity => activity!["inputs"]!.AsArray()).ToArray();
        Assert.NotEmpty(intrinsicInputs);
        Assert.All(intrinsicInputs, input => Assert.Equal((false, false), Flags(input!)));

        static (bool IsSensitive, bool IsCredential) Flags(JsonNode input) =>
            (Assert.IsAssignableFrom<JsonValue>(input["isSensitive"]).GetValue<bool>(),
                Assert.IsAssignableFrom<JsonValue>(input["isCredential"]).GetValue<bool>());

        static InputDefinition Input(string referenceKey) =>
            new(referenceKey, referenceKey, new TypeReference("String"), null, referenceKey, null, IsNullable: true);
    }

    [Fact]
    public void Availability_contract_can_explain_installed_but_unavailable_entries()
    {
        var response = typeof(ActivityAuthoringCatalogView);
        var descriptor = CollectionElementType(response.GetProperty("Activities")!.PropertyType);

        Assert.Equal(typeof(bool), descriptor.GetProperty("Available")!.PropertyType);
        Assert.Equal(typeof(string), Nullable.GetUnderlyingType(descriptor.GetProperty("AvailabilityReason")!.PropertyType) ?? descriptor.GetProperty("AvailabilityReason")!.PropertyType);
    }

    [Fact]
    public void Outcome_ports_expose_explicit_or_name_based_stable_references()
    {
        var handler = typeof(ActivitiesDesignApiFeature).Assembly.GetType(
            "Elsa.Activities.Design.Api.Services.ActivityAuthoringCatalogReader")!;
        var toPorts = handler.GetMethod("ToPorts", BindingFlags.NonPublic | BindingFlags.Static)!;
        var facet = new ActivityDesignFacet("elsa.outcomes", "1", System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            ports = new object[]
            {
                new { referenceKey = "approved", name = "Approved", type = "outcome" },
                new { name = "Rejected", type = "outcome" }
            }
        }));

        var ports = Assert.IsAssignableFrom<IEnumerable<ActivityPortDescriptorView>>(toPorts.Invoke(null, [facet])).ToArray();

        Assert.Equal([("approved", "Approved"), ("Rejected", "Rejected")], ports.Select(x => (x.ReferenceKey, x.Name)));
    }

    [Fact]
    public void Catalog_handler_reads_persisted_versions_and_applies_availability_policy()
    {
        var handler = typeof(ActivitiesDesignApiFeature).Assembly.GetType(
            "Elsa.Activities.Design.Api.Services.ActivityAuthoringCatalogReader");
        Assert.NotNull(handler);
        var dependencies = handler!.GetConstructors().Single().GetParameters().Select(parameter => parameter.ParameterType.FullName).ToArray();

        Assert.Contains("Elsa.Activities.Design.Persistence.Core.Stores.IActivityDefinitionStore", dependencies);
        Assert.Contains("Elsa.Activities.Design.Persistence.Core.Stores.IActivityDefinitionVersionStore", dependencies);
        Assert.Contains("Elsa.Activities.Design.Core.Contracts.IActivityAvailabilityEvaluator", dependencies);
        Assert.Contains("Elsa.Activities.Design.Core.Stores.IActivityAvailabilitySettingsStore", dependencies);
        Assert.Contains("Elsa.Activities.Design.Api.Contracts.IActivityFeatureAttributionResolver", dependencies);
    }

    private static RouteEndpoint FindCatalogEndpoint()
    {
        using var services = new ServiceCollection().AddRouting().AddElsaEndpoints().BuildServiceProvider();
        var routes = new TestEndpointRouteBuilder(services);
        ActivitiesDesignApi.MapActivitiesDesignApi(routes);
        return Assert.Single(routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(), endpoint =>
            endpoint.RoutePattern.RawText == CatalogRoute &&
            endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is [var method] && method == HttpMethods.Get);
    }

    private static Type CollectionElementType(Type collectionType) =>
        collectionType.IsArray
            ? collectionType.GetElementType()!
            : collectionType.GetInterfaces().Append(collectionType)
                .First(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                .GenericTypeArguments[0];

    private static void AssertProperties(Type type, params string[] names) =>
        Assert.All(names, name => Assert.NotNull(type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)));

    private sealed class NoFeatureAttribution : IActivityFeatureAttributionResolver
    {
        public ValueTask<string?> ResolveProvidingFeatureAsync(string activityTypeKey, CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(null);
    }

}
