using Elsa.Activities.Design.Api.Contracts;
using System.Collections.Immutable;
using Elsa.Primitives.Models;
using System.Text;
using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Nodes;
using Elsa.Api.AspNetCore;
using Elsa.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Services;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Graph.Design.Services;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Api.Capabilities.Models;
using Elsa.Api.Capabilities.Extensions;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Diagnostics;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Design.Api.Tests;

public sealed class ActivityDataSelectionContextTests
{
    [Fact]
    public void Whole_value_query_path_is_an_optional_array_in_the_generated_schema()
    {
        var schema = JsonSchemaExporter.GetJsonSchemaAsNode(ActivitiesDesignWire.Context.GetTypeInfo(typeof(ActivityDataSelectionQuery))!);
        using var document = JsonDocument.Parse(schema.ToJsonString());
        Assert.Equal("array", document.RootElement.GetProperty("properties").GetProperty("memberPath").GetProperty("type").GetString());
        if (document.RootElement.TryGetProperty("required", out var required))
            Assert.DoesNotContain(required.EnumerateArray(), member => member.GetString() == "memberPath");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"includeSources\":true,\"take\":100,\"shapeLimits\":{\"maximumDepth\":4,\"maximumMembers\":128}}")]
    public async Task Omitted_query_members_use_the_same_whole_value_defaults_as_an_explicit_empty_path(string queryJson)
    {
        using var fixture = new Fixture();
        var before = fixture.Store.Draft.State;
        var request = fixture.Request() with { Query = new() };
        var expected = await InvokeJson(fixture, request, "{\"includeSources\":true,\"skip\":0,\"take\":100,\"memberPath\":[],\"shapeLimits\":{\"maximumDepth\":4,\"maximumMembers\":128}}");
        var actual = await InvokeJson(fixture, request, queryJson);

        Assert.Equal("empty", actual.State);
        Assert.Equal(expected.ContextRevision, actual.ContextRevision);
        Assert.Equal(JsonSerializer.Serialize(expected, ActivitiesDesignWire.Context.GetTypeInfo(typeof(ActivityDataSelectionContextResponse))!),
            JsonSerializer.Serialize(actual, ActivitiesDesignWire.Context.GetTypeInfo(typeof(ActivityDataSelectionContextResponse))!));
        Assert.Same(before, fixture.Store.Draft.State);
        Assert.Equal(5, fixture.Store.Draft.Revision);
    }

    private static async Task<ActivityDataSelectionContextResponse> InvokeJson(Fixture fixture, ActivityDataSelectionContextRequest request, string queryJson)
    {
        using var services = new ServiceCollection().AddLogging().AddRouting().AddElsaEndpoints()
            .AddSingleton(fixture.Service).BuildServiceProvider();
        var routes = new TestEndpointRouteBuilder(services);
        ActivitiesDesignApi.MapActivitiesDesignApi(routes);
        var endpoint = Assert.Single(routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(),
            route => route.RoutePattern.RawText == "/design/activities/drafts/{draftId}/activity-data/context");
        var wire = JsonNode.Parse(JsonSerializer.Serialize(request, ActivitiesDesignWire.Context.GetTypeInfo(typeof(ActivityDataSelectionContextRequest))!))!;
        wire["query"] = JsonNode.Parse(queryJson);
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Method = "POST";
        http.Request.Path = "/design/activities/drafts/draft/activity-data/context";
        http.Request.RouteValues["draftId"] = "draft";
        http.Request.ContentType = "application/json";
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(wire.ToJsonString()));
        http.Response.Body = new MemoryStream();
        await endpoint.RequestDelegate!(http);
        http.Response.Body.Position = 0;
        Assert.Equal("no-store", http.Response.Headers.CacheControl.ToString());
        return (await JsonSerializer.DeserializeAsync(http.Response.Body,
            (System.Text.Json.Serialization.Metadata.JsonTypeInfo<ActivityDataSelectionContextResponse>)ActivitiesDesignWire.Context.GetTypeInfo(typeof(ActivityDataSelectionContextResponse))!))!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Configured_host_metadata_filters_refuse_neutral_discovery_before_private_reads(bool symbolFilter)
    {
        var filter = new RestrictedMetadata();
        using var fixture = new Fixture(configure: services =>
        {
            if (symbolFilter) services.AddSingleton<IExpressionAuthoringSymbolFilter>(filter);
            else services.AddSingleton<IExpressionAuthoringContextFilter>(filter);
        });
        var result = await fixture.Service.ResolveAsync(fixture.Request(), default);
        Assert.Equal("unavailable", result.State);
        Assert.Equal("activity-data.metadata-policy-unavailable", result.Code);
        Assert.Null(result.Analysis);
        Assert.Equal(0, fixture.Store.DraftReads);
        Assert.Equal(0, fixture.Lookup.Reads);
        Assert.Equal(0, filter.Calls);
        Assert.Equal(5, fixture.Store.Draft.Revision);
    }

    [Theory]
    [InlineData("take")]
    [InlineData("depth")]
    [InlineData("members")]
    [InlineData("path")]
    [InlineData("skip")]
    public async Task Requests_beyond_shared_analysis_limits_are_refused_before_reading_the_draft(string limit)
    {
        using var fixture = new Fixture();
        var query = new ActivityDataSelectionQuery();
        query = limit switch
        {
            "take" => query with { Take = 101 },
            "depth" => query with { ShapeLimits = new(17, 512) },
            "members" => query with { ShapeLimits = new(16, 513) },
            "skip" => query with { Skip = 10001 },
            _ => query with { MemberPath = [.. Enumerable.Repeat("member", 65)] }
        };
        var result = await fixture.Service.ResolveAsync(fixture.Request() with { Query = query }, default);
        Assert.Equal("invalid", result.State);
        Assert.Equal("activity-data.request-invalid", result.Code);
        Assert.Equal(0, fixture.Store.DraftReads);
        Assert.Equal(0, fixture.Lookup.Reads);
    }

    [Fact]
    public async Task An_untouched_unsaved_graph_is_analyzed_without_changing_the_saved_provider_state()
    {
        using var fixture = new Fixture();
        var before = fixture.Store.Draft.State.Provider.Payload.GetRawText();
        var request = fixture.Request("unsaved-node") with { CurrentSnapshot = Element(State("unsaved-node")) };
        var result = await fixture.Service.ResolveAsync(request, default);
        Assert.Equal("empty", result.State);
        Assert.Equal("5", result.BaseRevision);
        Assert.Equal("unsaved-node", result.Analysis!.Target!.Target.NodeId);
        Assert.NotNull(result.ContextRevision);
        Assert.NotNull(result.SnapshotHash);
        Assert.Equal(before, fixture.Store.Draft.State.Provider.Payload.GetRawText());
        Assert.Equal(5, fixture.Store.Draft.Revision);
    }

    [Fact]
    public async Task Real_shared_analysis_rejects_a_missing_producer_with_a_located_finding()
    {
        using var fixture = new Fixture();
        var request = fixture.Request() with { Query = new() { Source = ArgumentValue.FromClr(Element(new
        { producerNodeId = "missing", projectionKey = "$result", producerScopeId = "workflow" }), "ActivityResult") } };
        var result = await fixture.Service.ResolveAsync(request, default);
        Assert.Equal("invalid", result.State);
        Assert.Contains(result.Analysis!.Findings, x => x.Path == "saved-node/inputs/value");
        Assert.True(fixture.Lookup.Reads > 0);
    }

    [Fact]
    public async Task Real_source_bindings_serialize_through_the_owner_context_without_runtime_reflection_fallback()
    {
        using var fixture = new Fixture();
        var state = fixture.Store.Draft.State;
        fixture.Store.Draft.State = state with { Contract = state.Contract with
        { Inputs = [new("declared", "Declared", new("String"), false, true, null, "elsa.json")] } };
        var result = await fixture.Service.ResolveAsync(fixture.Request(), default);
        Assert.Equal("supported", result.State);
        // ADR 0091: an argument value is carried as JSON, so the binding holds the variable reference's JSON form.
        var binding = Assert.Single(result.Analysis!.Sources).Binding!;
        Assert.Equal("Input", binding.ExpressionType);
        Assert.Equal(JsonValueKind.Object, Assert.IsType<JsonElement>(binding.Value).ValueKind);
        Assert.True(VariableReference.TryParse(binding.Value, out var reference));
        Assert.Equal("declared", reference!.ReferenceKey);
        Assert.True(reference.IsWorkflowScope);
        var json = JsonSerializer.Serialize(result, ActivitiesDesignWire.Context.GetTypeInfo(typeof(ActivityDataSelectionContextResponse))!);
        Assert.Contains("\"referenceKey\":\"declared\"", json);
        Assert.DoesNotContain("producerNodeId", json);
    }

    [Fact]
    public async Task The_picker_receives_a_declared_input_shape_as_unknown_without_members()
    {
        using var fixture = new Fixture(configure: services => services.AddSingleton<IActivitySerializedShapeSource>(new DeclaredShape()));
        var state = fixture.Store.Draft.State;
        fixture.Store.Draft.State = state with { Contract = state.Contract with
        { Inputs = [new("declared", "Declared", new("shop.address"), false, true, null, "elsa.json")] } };
        var result = await fixture.Service.ResolveAsync(fixture.Request(), default);
        var shape = Assert.Single(result.Analysis!.Sources).Shape;
        Assert.Equal(ActivitySerializedShapeState.Unknown, shape.State);
        Assert.Equal("activity.shape.serialization-profile-unbound", shape.ReasonCode);
        Assert.Equal(new TypeReference("shop.address"), shape.Type);
        Assert.Empty(shape.Members);
    }

    private sealed class DeclaredShape : IActivitySerializedShapeSource
    {
        public ValueTask<ActivitySerializedShape?> DescribeResultAsync(IActivityDefinitionVersion admittedVersion, string projectionKey,
            ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ActivitySerializedShape?>(null);
        public ValueTask<ActivitySerializedShape?> DescribeDeclaredTypeAsync(TypeReference declaredType, string ownerContractIdentity,
            ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ActivitySerializedShape?>(new(ActivitySerializedShapeState.Declared, ActivitySerializedValueKind.Object,
                declaredType, ownerContractIdentity, "profile", "metadata")
            {
                ReasonCode = "activity.shape.declared-type",
                Members = [new("city", "City", new(ActivitySerializedShapeState.Known, ActivitySerializedValueKind.Scalar, new("String"), ownerContractIdentity, "profile", "metadata"))]
            });
    }

    /// <summary>
    /// A browsed activity result in an activity definition's graph carries the complete binding the client stores,
    /// without a runtime scope, where the owning structure states that no earlier producer run leads to the reader; a
    /// structure that says one can is listed with a reason and no binding. The structure is test-local, because this
    /// owner composes no activity module.
    /// </summary>
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "EarlierProducerRun")]
    public async Task A_browsed_result_carries_a_scope_free_binding_only_where_its_structure_admits_one(bool repeats, string? reasonCode)
    {
        using var fixture = new Fixture(configure: services => services.AddSingleton<IActivityStructureHandler>(new StepsHandler()));
        fixture.Store.Draft.State = StepsState(repeats);
        var result = await fixture.Service.ResolveAsync(fixture.Request("consumer"), default);
        Assert.Equal("supported", result.State);
        Assert.Empty(result.Analysis!.Findings);
        var source = Assert.Single(result.Analysis.Sources, source => source.Id == "activity:producer:$result");
        Assert.Equal(ActivityChildResultAvailability.Definite, source.Availability);
        Assert.Equal(reasonCode, source.ReasonCode);
        var json = JsonSerializer.Serialize(result, ActivitiesDesignWire.Context.GetTypeInfo(typeof(ActivityDataSelectionContextResponse))!);
        Assert.DoesNotContain("producerScopeId", json);
        if (reasonCode is not null)
        {
            Assert.Null(source.Binding);
            return;
        }
        Assert.Equal("ActivityResult", source.Binding!.ExpressionType);
        var payload = Assert.IsType<JsonElement>(source.Binding.Value);
        Assert.Equal("producer", payload.GetProperty("producerNodeId").GetString());
        Assert.Equal("$result", payload.GetProperty("projectionKey").GetString());
        Assert.False(payload.TryGetProperty("producerScopeId", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Denied_catalog_or_provider_payload_discloses_neither_state_nor_target(bool providerDenied)
    {
        using var fixture = new Fixture();
        fixture.Catalog.Allowed = providerDenied;
        fixture.Actor.Payload = !providerDenied;
        var result = await fixture.Service.ResolveAsync(fixture.Request(), default);
        Assert.Equal("denied", result.State);
        Assert.Null(result.Analysis);
        Assert.Null(result.BaseRevision);
        Assert.Null(result.SnapshotHash);
        Assert.Equal(0, fixture.Lookup.Reads);
        if (!providerDenied) Assert.Equal(0, fixture.Store.DraftReads);
    }

    [Fact]
    public async Task An_actor_catalog_subset_blocks_private_version_metadata_before_lookup()
    {
        using var fixture = new Fixture();
        fixture.Catalog.IncludeVersion = false;
        var result = await fixture.Service.ResolveAsync(fixture.Request(), default);
        Assert.Equal("activity-data.catalog-denied", result.Code);
        Assert.Null(result.Analysis);
        Assert.Equal(0, fixture.Lookup.Reads);
    }

    [Fact]
    public async Task A_foreign_tenant_draft_does_not_disclose_revision_or_target_metadata()
    {
        using var fixture = new Fixture();
        fixture.Store.Draft = new() { Id = "draft", DefinitionId = "definition", TenantId = "foreign", Revision = 5, State = State("saved-node") };
        var result = await fixture.Service.ResolveAsync(fixture.Request(), default);
        Assert.Equal("activity-data.resource-unavailable", result.Code);
        Assert.Null(result.BaseRevision);
        Assert.Null(result.Analysis);
        Assert.Equal(0, fixture.Lookup.Reads);
    }

    [Fact]
    public async Task Unaddable_but_readable_catalog_versions_remain_explainable()
    {
        using var fixture = new Fixture();
        fixture.Catalog.Available = false;
        Assert.Equal("empty", (await fixture.Service.ResolveAsync(fixture.Request(), default)).State);
    }

    [Fact]
    public async Task Stale_base_and_forged_snapshot_hashes_never_reach_metadata_analysis()
    {
        using var fixture = new Fixture();
        Assert.Equal("stale", (await fixture.Service.ResolveAsync(fixture.Request() with { ExpectedBaseRevision = 4 }, default)).State);
        Assert.Equal("stale", (await fixture.Service.ResolveAsync(fixture.Request() with { SnapshotHash = "forged" }, default)).State);
        Assert.Equal(0, fixture.Lookup.Reads);
    }

    [Fact]
    public async Task Unsaved_provider_schema_drift_is_not_a_provider_migration()
    {
        using var fixture = new Fixture();
        var state = State("unsaved-node");
        state = state with { Provider = state.Provider with { SchemaVersion = "2" } };
        var result = await fixture.Service.ResolveAsync(fixture.Request("unsaved-node") with { CurrentSnapshot = Element(state) }, default);
        Assert.Equal("incompatible", result.State);
        Assert.Equal(0, fixture.Lookup.Reads);
    }

    [Fact]
    public async Task Source_owned_read_only_content_can_be_inspected_but_not_replaced_by_a_proposed_state()
    {
        using var fixture = new Fixture();
        fixture.Store.Owner = new ActivityDefinitionAuthoringState
        {
            Id = "definition", DefinitionId = "definition", TenantId = "tenant",
            ContentAuthority = new(ActivityContentAuthorityKind.ProviderSource, "provider", "source")
        };
        Assert.Equal("empty", (await fixture.Service.ResolveAsync(fixture.Request(), default)).State);
        var result = await fixture.Service.ResolveAsync(fixture.Request("changed") with { CurrentSnapshot = Element(State("changed")) }, default);
        Assert.Equal("activity-data.read-only", result.Code);
        Assert.Null(result.Analysis);
    }

    [Fact]
    public async Task Publication_during_analysis_discards_a_changed_snapshot_even_without_a_revision_increment()
    {
        using var fixture = new Fixture(store => store.Draft.Status = ActivityDefinitionDraftStatus.Published);
        var savedState = fixture.Store.Draft.State;
        var result = await fixture.Service.ResolveAsync(fixture.Request("changed") with { CurrentSnapshot = Element(State("changed")) }, default);
        Assert.Equal("stale", result.State);
        Assert.Equal("activity-data.base-stale", result.Code);
        Assert.Null(result.Analysis);
        Assert.Null(result.ContextRevision);
        Assert.Equal(5, fixture.Store.Draft.Revision);
        Assert.Equal(ActivityDefinitionDraftStatus.Published, fixture.Store.Draft.Status);
        Assert.Same(savedState, fixture.Store.Draft.State);
        Assert.True(fixture.Lookup.Reads > 0);
    }

    [Theory]
    [InlineData("provider", true, "denied")]
    [InlineData("manage", true, "denied")]
    [InlineData("profile", true, "stale")]
    [InlineData("owner-kind", true, "denied")]
    [InlineData("owner-key", true, "stale")]
    [InlineData("owner-tenant", true, "denied")]
    [InlineData("provider", false, "empty")]
    [InlineData("manage", false, "empty")]
    [InlineData("profile", false, "stale")]
    public async Task Inflight_authority_changes_do_not_disclose_a_now_inadmissible_snapshot(string change, bool changedSnapshot, string expected)
    {
        Fixture? fixture = null;
        using (fixture = new Fixture(store =>
        {
            if (change == "provider") fixture!.Actor.Author = false;
            else if (change == "manage") fixture!.Actor.Manage = false;
            else if (change == "profile") fixture!.Actor.Profile = "profile-2";
            else
                store.Owner = new ActivityDefinitionAuthoringState {
                    Id = store.Owner.Id, DefinitionId = store.Owner.DefinitionId,
                    TenantId = change == "owner-tenant" ? "other-tenant" : store.Owner.TenantId,
                    ContentAuthority = change == "owner-kind" ? new(ActivityContentAuthorityKind.ProviderSource, "provider", "source")
                        : store.Owner.ContentAuthority with { AuthorityKey = "changed-owner" }
                };
        }))
        {
            var saved = fixture.Store.Draft.State;
            var request = fixture.Request();
            if (changedSnapshot) request = fixture.Request("changed") with { CurrentSnapshot = Element(State("changed")) };
            var result = await fixture.Service.ResolveAsync(request, default);
            Assert.Equal(expected, result.State);
            Assert.True(fixture.Actor.Payload);
            Assert.True(fixture.Catalog.Allowed);
            Assert.True(fixture.Lookup.Reads > 0);
            Assert.Equal(5, fixture.Store.Draft.Revision);
            Assert.Same(saved, fixture.Store.Draft.State);
            if (expected == "empty") Assert.NotNull(result.Analysis);
            else Assert.Null(result.Analysis);
            // Losing authoring privileges never makes an unchanged saved definition unreadable.
            // A profile change invalidates the inflight response; a fresh read uses its current identity.
            if (!changedSnapshot)
                Assert.Equal("empty", (await fixture.Service.ResolveAsync(fixture.Request(), default)).State);
        }
    }

    [Fact]
    public async Task An_unchanged_published_draft_remains_browsable_with_a_distinct_context_identity()
    {
        using var fixture = new Fixture();
        var active = await fixture.Service.ResolveAsync(fixture.Request(), default);
        fixture.Store.Draft.Status = ActivityDefinitionDraftStatus.Published;
        var published = await fixture.Service.ResolveAsync(fixture.Request(), default);
        Assert.Equal("empty", active.State);
        Assert.Equal("empty", published.State);
        Assert.NotNull(published.Analysis);
        Assert.NotNull(published.ContextRevision);
        Assert.NotEqual(active.ContextRevision, published.ContextRevision);
        Assert.Equal(active.SnapshotHash, published.SnapshotHash);
        var changed = await fixture.Service.ResolveAsync(fixture.Request("changed") with { CurrentSnapshot = Element(State("changed")) }, default);
        Assert.Equal("activity-data.read-only", changed.Code);
        Assert.Null(changed.Analysis);
    }

    [Fact]
    public async Task Malformed_owned_snapshots_and_client_authority_fields_are_rejected()
    {
        using var fixture = new Fixture();
        var malformed = State("saved-node") with { Provider = new(GraphActivityProvider.Key, "1", JsonDocument.Parse("{}").RootElement.Clone()) };
        var result = await fixture.Service.ResolveAsync(fixture.Request() with { CurrentSnapshot = Element(malformed) }, default);
        Assert.Equal("invalid", result.State);
        Assert.Contains(result.Analysis!.Findings, x => x.Path == "/rootActivity");
        var inventedNode = System.Text.Json.Nodes.JsonNode.Parse(Element(State("saved-node")).GetRawText())!.AsObject();
        inventedNode["permissions"] = new System.Text.Json.Nodes.JsonArray("all");
        var invented = Element(inventedNode);
        Assert.Equal("activity-data.snapshot-invalid", (await fixture.Service.ResolveAsync(fixture.Request() with { CurrentSnapshot = invented }, default)).Code);
    }

    [Fact]
    public async Task A_catalog_change_during_metadata_work_discards_the_response()
    {
        using var fixture = new Fixture();
        fixture.Catalog.ChangeAfterFirstRead = true;
        var result = await fixture.Service.ResolveAsync(fixture.Request(), default);
        Assert.Equal("activity-data.catalog-stale", result.Code);
        Assert.Null(result.Analysis);
    }

    [Fact]
    public async Task Context_identity_changes_with_the_actor_authorization_profile()
    {
        using var fixture = new Fixture();
        var first = await fixture.Service.ResolveAsync(fixture.Request(), default);
        fixture.Actor.Profile = "revoked-and-restored-profile";
        var second = await fixture.Service.ResolveAsync(fixture.Request(), default);
        Assert.NotEqual(first.ContextRevision, second.ContextRevision);
    }

    [Fact]
    public void Wire_rejects_missing_or_string_base_revision_and_unrecognized_client_authority()
    {
        var info = ActivitiesDesignWire.Context.GetTypeInfo(typeof(ActivityDataSelectionContextRequest))!;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"contractVersion":"1","documentRevision":"1","target":{"nodeId":"node","inputKey":"value"}}""", info));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"contractVersion":"1","expectedBaseRevision":"5","documentRevision":"1","target":{"nodeId":"node","inputKey":"value"}}""", info));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"contractVersion":"1","expectedBaseRevision":5,"documentRevision":"1","target":{"nodeId":"node","inputKey":"value"},"expectedType":"private-type"}""", info));
    }

    [Fact]
    public async Task Scoped_draft_wrapper_keeps_provider_diagnostics_and_adds_real_located_read_failures()
    {
        using var fixture = new Fixture();
        var state = State("saved-node");
        state = state with { Provider = state.Provider with { Payload = Element(new
        {
            rootActivity = new { nodeId = "saved-node", activityVersionId = "native-version", inputs = new[] { new { referenceKey = "value", value = new
            { expressionType = "ActivityResult", value = new { producerNodeId = "missing", projectionKey = "$result", producerScopeId = "workflow" } } } }, outputs = Array.Empty<object>() },
            variables = Array.Empty<object>(), outputMappings = Array.Empty<object>()
        }) } };
        var original = new CountingValidator();
        var wrapper = new ActivityDataSelectionDraftValidator(original, [fixture.Projector], [fixture.Analyzer]);
        var result = await wrapper.ValidateAsync(new("definition", "draft", 5, state));
        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, x => x.Code == "provider.warning");
        var diagnostic = Assert.Single(result.Diagnostics, x => x.Code == "activity.data-selection.invalid");
        Assert.Equal(GraphActivityProvider.Key, diagnostic.Location!.ProviderKey);
        Assert.Equal("value", diagnostic.Location.ReferenceKey);
        Assert.Equal(new ActivityNodeOrigin("AuthoredNode", "saved-node"), Assert.Single(diagnostic.Location.NodeOrigin!));
        Assert.Null(diagnostic.Location.JsonPointer);
        Assert.Equal("saved-node/inputs/value", diagnostic.Metadata["validationPath"]);
        Assert.Equal(1, original.Calls);
    }

    [Fact]
    public async Task Wrapper_preserves_borrowed_host_singleton_lifetime_without_capturing_a_request_scope()
    {
        var original = new CountingValidator();
        var services = new ServiceCollection();
        services.AddSingleton<IActivityDraftValidator>(original);
        services.AddScoped<IActivityDataSelectionAnalyzer, UnusedAnalyzer>();
        DataSelectionDraftValidationRegistration.Register(services);
        DataSelectionDraftValidationRegistration.Register(services);
        using (var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }))
        {
            using var first = provider.CreateScope();
            using var second = provider.CreateScope();
            var firstWrapper = first.ServiceProvider.GetRequiredService<IActivityDraftValidator>();
            var secondWrapper = second.ServiceProvider.GetRequiredService<IActivityDraftValidator>();
            Assert.NotSame(firstWrapper, secondWrapper);
            await firstWrapper.ValidateAsync(new("definition", "draft", 5, State("saved-node")));
            await secondWrapper.ValidateAsync(new("definition", "draft", 5, State("saved-node")));
        }
        Assert.Equal(2, original.Calls);
        Assert.Equal(0, original.Disposals);
    }

    [Fact]
    public async Task Shared_draft_authority_cannot_be_omitted_after_a_valid_default_verdict()
    {
        var wrapper = new ActivityDataSelectionDraftValidator(new CountingValidator(), [], []);
        await Assert.ThrowsAsync<InvalidOperationException>(() => wrapper.ValidateAsync(new("definition", "draft", 5, State("saved-node"))).AsTask());
    }

    [Fact]
    public async Task Independent_capability_composes_with_the_other_owner_without_optional_language_services()
    {
        var services = new ServiceCollection();
        new ActivitiesDesignApiFeature().ConfigureServices(services);
        services.AddApiCapabilities();
        await using var alone = services.BuildServiceProvider();
        var activity = Assert.Single((await alone.GetRequiredService<IApiCapabilityCatalog>().GetAsync()).Capabilities, x => x.Id == "elsa.api.activity-data-selection");
        Assert.Equal("1", activity.ContractVersion);
        Assert.Equal("activity-data-context", Assert.Single(activity.Links).Rel);
        services.AddApiCapabilitySource<OtherOwnerCapability>();
        await using var combined = services.BuildServiceProvider();
        Assert.Equal(2, Assert.Single((await combined.GetRequiredService<IApiCapabilityCatalog>().GetAsync()).Capabilities, x => x.Id == "elsa.api.activity-data-selection").Links.Count);
    }

    private static JsonElement Element<T>(T value) => JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static ActivityDefinitionDraftState State(string node) => new(new("1", [], [], [new("done", "Done", true)]),
        new(GraphActivityProvider.Key, "1", Element(new { rootActivity = new { nodeId = node, activityVersionId = "native-version", inputs = Array.Empty<object>(), outputs = Array.Empty<object>() },
            variables = Array.Empty<object>(), outputMappings = Array.Empty<object>() })), new Dictionary<string, string>());

    private static ActivityDefinitionDraftState StepsState(bool repeats)
    {
        static object Leaf(string node) => new { nodeId = node, activityVersionId = "native-version", inputs = Array.Empty<object>(), outputs = Array.Empty<object>() };
        return new(new("1", [], [], [new("done", "Done", true)]),
            new(GraphActivityProvider.Key, "1", Element(new
            {
                rootActivity = new
                {
                    nodeId = "steps", activityVersionId = "native-version", inputs = Array.Empty<object>(), outputs = Array.Empty<object>(),
                    structure = new { kind = StepsHandler.StructureKind, schemaVersion = "1", payload = new { steps = new[] { Leaf("producer"), Leaf("consumer") }, repeats } }
                },
                variables = Array.Empty<object>(), outputMappings = Array.Empty<object>()
            })), new Dictionary<string, string>());
    }

    /// <summary>Runs its steps in order; whether a step's earlier runs lead to a later one is stated by the payload.</summary>
    private sealed class StepsHandler : IActivityStructureHandler
    {
        internal const string StructureKind = "test.steps";
        public string Kind => StructureKind;
        public string SchemaVersion => "1";
        public IReadOnlyCollection<ActivityChildProjection> ProjectChildren(ActivityNode activity) => [new("steps", Read(activity).Steps)];
        public ActivityNode ReplaceChildren(ActivityNode activity, IReadOnlyCollection<ActivityChildProjection> childProjections) => activity;
        public ActivityNodeStructure CompileExecutableStructure(ActivityNode activity) => throw new NotSupportedException();
        public ActivityChildResultFacts AssessChildResult(ActivityNode activity, string producerChildNodeId, string consumerChildNodeId)
        {
            var steps = Read(activity);
            var order = steps.Steps.Select(step => step.NodeId).ToList();
            return new(order.IndexOf(producerChildNodeId) < order.IndexOf(consumerChildNodeId)
                ? ActivityChildResultAvailability.Definite
                : ActivityChildResultAvailability.Unavailable) { EarlierProducerRunCanReachConsumer = steps.Repeats };
        }
        private static StepsPayload Read(ActivityNode activity) =>
            activity.Structure!.Payload.Deserialize<StepsPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        private sealed record StepsPayload(ActivityNode[] Steps, bool Repeats);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly IServiceScope _scope;
        internal Store Store { get; } = new();
        internal Actor Actor { get; } = new();
        internal Catalog Catalog { get; } = new();
        internal Lookup Lookup { get; } = new();
        internal ActivityDataSelectionContextService Service { get; }
        internal IActivityDataSelectionAnalyzer Analyzer { get; }
        internal IActivityDataSelectionDocumentProjector Projector { get; }
        internal Fixture(Action<Store>? afterAnalysis = null, Action<IServiceCollection>? configure = null)
        {
            var services = new ServiceCollection();
            services.AddOptions();
            new Elsa.Events.EventsFeature().ConfigureServices(services);
            new WorkflowDesignValidationsFeature().ConfigureServices(services);
            services.AddSingleton<IActivityDefinitionLookup>(Lookup);
            configure?.Invoke(services);
            _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            _scope = _provider.CreateScope();
            var structures = _scope.ServiceProvider.GetRequiredService<IActivityStructureService>();
            var projector = new GraphActivityProvider(structures, new ActivityContractAuthoringValidator(new Capabilities()));
            Projector = projector;
            Analyzer = _scope.ServiceProvider.GetRequiredService<IActivityDataSelectionAnalyzer>();
            var contextAnalyzer = afterAnalysis is null ? Analyzer : new CompletingAnalyzer(Analyzer, () => afterAnalysis(Store));
            Service = new(Store, Store, Actor, [Catalog], [projector], [contextAnalyzer], structures,
                _scope.ServiceProvider.GetServices<IExpressionAuthoringContextFilter>(),
                _scope.ServiceProvider.GetServices<IExpressionAuthoringSymbolFilter>());
        }
        internal ActivityDataSelectionContextRequest Request(string node = "saved-node") => new("draft", "1", 5, "edit-7", new(node, "value"));
        public void Dispose() { _scope.Dispose(); _provider.Dispose(); }
    }

    private sealed class RestrictedMetadata : IExpressionAuthoringContextFilter, IExpressionAuthoringSymbolFilter
    {
        internal int Calls { get; private set; }
        public ValueTask<ExpressionAuthoringContext?> FilterAsync(ExpressionAuthoringContext context, ExpressionAuthoringAuthorization authorization, CancellationToken cancellationToken)
        { Calls++; throw new InvalidOperationException("Neutral acquisition must not fabricate an expression context."); }
        public ValueTask<ExpressionSymbol?> FilterAsync(ExpressionSymbol symbol, ExpressionAuthoringContext context, ExpressionAuthoringAuthorization authorization, CancellationToken cancellationToken)
        { Calls++; throw new InvalidOperationException("Neutral acquisition must not fabricate an expression symbol."); }
    }

    private sealed class Actor : IActivityAuthoringContextAsync
    {
        internal bool Payload { get; set; } = true;
        internal bool Author { get; set; } = true;
        internal bool Manage { get; set; } = true;
        internal string Profile { get; set; } = "profile-1";
        public string? TenantId => "tenant";
        public string ActorId => "actor";
        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(Profile);
        public ValueTask<bool> CanReadProviderPayloadAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult(Payload);
        public ValueTask<bool> CanAuthorProviderAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult(Author);
        public ValueTask<bool> CanManageActivityDefinitionsAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(Manage);
    }

    private sealed class Store : IActivityDefinitionDraftStore, IActivityDefinitionAuthoringStore
    {
        internal ActivityDefinitionDraft Draft { get; set; } = new() { Id = "draft", DefinitionId = "definition", TenantId = "tenant", Revision = 5, State = State("saved-node") };
        internal ActivityDefinitionAuthoringState Owner { get; set; } = new() { Id = "definition", DefinitionId = "definition", TenantId = "tenant", ContentAuthority = new(ActivityContentAuthorityKind.Design, "design") };
        internal int DraftReads { get; private set; }
        Task<ActivityDefinitionDraft?> IActivityDefinitionDraftStore.FindAsync(string draftId, CancellationToken cancellationToken) { DraftReads++; return Task.FromResult<ActivityDefinitionDraft?>(Draft); }
        Task<IReadOnlyList<ActivityDefinitionDraft>> IActivityDefinitionDraftStore.ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken) => throw new NotSupportedException();
        Task<ActivityDefinitionAuthoringState?> IActivityDefinitionAuthoringStore.FindAsync(string definitionId, CancellationToken cancellationToken) => Task.FromResult<ActivityDefinitionAuthoringState?>(Owner);
        Task<IReadOnlyList<ActivityDefinitionAuthoringState>> IActivityDefinitionAuthoringStore.ListAsync(IEnumerable<string> ids, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Catalog : IActivityAuthoringCatalog
    {
        internal bool Allowed { get; set; } = true;
        internal bool IncludeVersion { get; set; } = true;
        internal bool Available { get; set; } = true;
        internal bool ChangeAfterFirstRead { get; set; }
        private int _reads;
        public ValueTask<bool> CanReadAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(Allowed);
        public ValueTask<ActivityAuthoringCatalogResult> ListAsync(CancellationToken cancellationToken = default)
        {
            _reads++;
            return ValueTask.FromResult(new ActivityAuthoringCatalogResult(Allowed, IncludeVersion ?
                [new("native-version", "Native", "1.0.0", ChangeAfterFirstRead && _reads > 1 ? "Changed" : "Native", "Test", null, Available, null, [])] : []));
        }
    }

    private sealed class Capabilities : IActivityContractCapabilityCatalog { public IReadOnlyCollection<ActivityContractTypeCapability> Types => []; }

    private sealed class CountingValidator : IActivityDraftValidator, IDisposable
    {
        internal int Calls { get; private set; }
        internal int Disposals { get; private set; }
        public ValueTask<ActivityDraftValidation> ValidateAsync(ActivityDraftValidationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(new ActivityDraftValidation(request.DraftId, request.Revision, true, DateTimeOffset.UnixEpoch,
                [new("provider.warning", ActivityDiagnosticSeverity.Warning, "Existing provider guidance.", new(request.SubjectKind, request.DraftId))]));
        }
        public void Dispose() => Disposals++;
    }

    private sealed class UnusedAnalyzer : IActivityDataSelectionAnalyzer
    {
        public ValueTask<ActivityDataSelectionAnalysis> AnalyzeAsync(ActivityDataSelectionDocument document, ActivityDataSelectionTarget? target = null,
            ActivityDataSelectionQuery? query = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException("No provider graph was claimed.");
    }

    private sealed class CompletingAnalyzer(IActivityDataSelectionAnalyzer inner, Action completed) : IActivityDataSelectionAnalyzer
    {
        public async ValueTask<ActivityDataSelectionAnalysis> AnalyzeAsync(ActivityDataSelectionDocument document, ActivityDataSelectionTarget? target = null,
            ActivityDataSelectionQuery? query = null, CancellationToken cancellationToken = default)
        {
            var analysis = await inner.AnalyzeAsync(document, target, query, cancellationToken);
            completed();
            return analysis;
        }
    }

    private sealed class OtherOwnerCapability : IApiCapabilitySource
    {
        public ValueTask<IReadOnlyCollection<ApiCapabilityDeclaration>> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyCollection<ApiCapabilityDeclaration>>([new("elsa.api.activity-data-selection", 1,
                [new("workflow-data-context", "design/workflows/activity-data/context")], "WorkflowOwner")]);
    }

    private sealed class Lookup : IActivityDefinitionLookup
    {
        internal int Reads { get; private set; }
        private readonly IActivityDefinitionVersion _version = new ActivityDefinitionVersionModel("native-version", "1.0.0", "native-definition", "native", "1", "native", "1",
            Element(new { }), "Test", "test", new ActivityDefinitionModel("native-definition", "Native", "Test", "Native", null),
            [new InputDefinition("value", "Value", new("String"), null, "Value", null, true)], [], [], ActivityExecutionType.Action, "hash");
        public Task<IActivityDefinitionVersion?> FindVersion(string versionId, CancellationToken cancellationToken = default) { Reads++; return Task.FromResult(versionId == _version.Id ? _version : null); }
        public Task<IActivityDefinitionVersion> GetVersion(string versionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IActivityDefinition> GetDefinition(string idOrActivityTypeKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IEnumerable<IActivityDefinition>> ListDefinitions(string? id = null, string? category = null, string? searchTerm = null, string? displayName = null, string? description = null,
            bool? tenantAgnostic = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IEnumerable<ActivityDefinitionVersionSummary>> ListVersions(string definitionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
