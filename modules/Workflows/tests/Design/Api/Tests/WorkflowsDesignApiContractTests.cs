using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Api.AspNetCore;
using Elsa.Api.Compatibility.Testing.Endpoints;
using Elsa.Expressions.Core.Models;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Primitives.Exceptions;
using Elsa.Testing;
using Elsa.Workflows.Design.Api.Authorization;
using Elsa.Workflows.Design.Api.Endpoints.Definitions.DeletePermanently;
using Elsa.Workflows.Design.Api.Endpoints.Definitions.Get;
using Elsa.Workflows.Design.Api.Endpoints.Definitions.List;
using Elsa.Workflows.Design.Api.Endpoints.Definitions.Restore;
using Elsa.Workflows.Design.Api.Endpoints.Definitions.SoftDelete;
using Elsa.Workflows.Design.Api.Endpoints.Definitions.UpdateMetadata;
using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Api.Services;
using Elsa.Workflows.Design.Api.Tests.Support;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Tests.Infrastructure;
using FastEndpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Xunit;

namespace Elsa.Workflows.Design.Api.Tests;

public sealed class WorkflowsDesignApiContractTests
{
    private const string EnumContractBody = """
        {
          "operationKey": "enum-contract",
          "name": "Enum contract",
          "state": {
            "rootActivity": {
              "nodeId": "root",
              "activityVersionId": "activity-version",
              "inputs": [
                {
                  "referenceKey": "input",
                  "value": { "value": "value" },
                  "conversion": { "mode": "json" }
                }
              ],
              "outputs": [],
              "intrinsic": {
                "kind": "setOutput",
                "valueType": { "alias": "String", "collectionKind": "single" }
              }
            },
            "outputs": [
              {
                "referenceKey": "output",
                "name": "Output",
                "type": { "alias": "String", "collectionKind": "single" },
                "displayName": "Output",
                "isNullable": false,
                "sourceRepresentation": "textValue"
              }
            ]
          }
        }
        """;

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Definition_API_round_trip_preserves_engineer_null_policies_without_authored_nullable_flags(bool defaultOnNull, bool undefinedAsNull)
    {
        await using var host = await AuthorizationHost.StartAsync();
        var body = JsonSerializer.Serialize(new { name = "Null policies", state = new {
            variables = Array.Empty<object>(), rootActivity = new { nodeId = "root", activityVersionId = "activity-version", inputs = Array.Empty<object>(), outputs = Array.Empty<object>() },
            inputs = new[] { new { referenceKey = "value", name = "Value", type = new { alias = "String", collectionKind = "Single" }, displayName = "Value", isNullable = true, isRequired = false } },
            outputs = Array.Empty<object>(), strategyOptions = new { nullHandling = new { defaultOnNull, undefinedAsNull } }
        }});
        using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/definitions/submit", body);
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(defaultOnNull, host.Domain.LastSubmittedState!.StrategyOptions!.NullHandling!.DefaultOnNull);
        Assert.Equal(undefinedAsNull, host.Domain.LastSubmittedState.StrategyOptions.NullHandling.UndefinedAsNull);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var state = json.RootElement.GetProperty("version").GetProperty("state");
        Assert.Equal(defaultOnNull, state.GetProperty("strategyOptions").GetProperty("nullHandling").GetProperty("defaultOnNull").GetBoolean());
        Assert.Equal(undefinedAsNull, state.GetProperty("strategyOptions").GetProperty("nullHandling").GetProperty("undefinedAsNull").GetBoolean());
        Assert.False(state.GetProperty("inputs")[0].TryGetProperty("isNullable", out _));
    }

    [Fact]
    public void Mapper_retains_the_owned_operations_and_two_candidate_validation_routes()
    {
        using var services = new ServiceCollection().AddRouting().AddElsaEndpoints().BuildServiceProvider();
        var routes = new TestEndpointRouteBuilder(services);

        Elsa.Workflows.Design.Api.WorkflowsDesignApi.MapWorkflowsDesignApi(routes);

        var endpoints = routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
        Assert.Equal(63, endpoints.Length);
        Assert.Equal(61, endpoints.Count(endpoint => !endpoint.RoutePattern.RawText!.EndsWith("/candidate-validation", StringComparison.Ordinal)));
        Assert.Equal(2, endpoints.Count(endpoint => endpoint.RoutePattern.RawText!.EndsWith("/candidate-validation", StringComparison.Ordinal)));
        Assert.Equal(63, endpoints.Select(endpoint => endpoint.Metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId).Distinct().Count() == 1 ? endpoints.Length : 0);

        foreach (var endpoint in endpoints)
        {
            Assert.Equal("Elsa.Workflows.Design.Api", endpoint.Metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId);
            Assert.Equal(EndpointAuthoringModels.MinimalApi, endpoint.Metadata.GetMetadata<EndpointAuthoringMetadata>()?.Model);
            Assert.NotNull(endpoint.Metadata.GetMetadata<EndpointSecurityDispositionMetadata>());
            Assert.NotNull(endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>());
            Assert.False(string.IsNullOrWhiteSpace(endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName));
        }
    }

    [Fact]
    public void Permission_metadata_contains_only_the_catalog_action()
    {
        using var services = new ServiceCollection().AddRouting().AddElsaEndpoints().BuildServiceProvider();
        var routes = new TestEndpointRouteBuilder(services);
        Elsa.Workflows.Design.Api.WorkflowsDesignApi.MapWorkflowsDesignApi(routes);

        var endpoint = routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Single(candidate => candidate.RoutePattern.RawText == "design/workflows/definitions/{definitionId}" &&
                                 candidate.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true);
        var disposition = Assert.IsType<EndpointSecurityDispositionMetadata>(endpoint.Metadata.GetMetadata<EndpointSecurityDispositionMetadata>());
        var policy = Assert.IsType<PermissionPolicyParseResult>(new PermissionPolicyCodec().Parse(disposition.Value!));
        Assert.Contains(PermissionKey.Normalize(WorkflowDesignPermissions.Read), policy.Descriptor!.Permissions);
        Assert.DoesNotContain(PermissionKey.Normalize(PermissionKey.Wildcard), policy.Descriptor.Permissions);
        Assert.Single(policy.Descriptor.Permissions);
        Assert.Contains("*/*", Assert.IsAssignableFrom<IAcceptsMetadata>(endpoint.Metadata.GetMetadata<IAcceptsMetadata>()).ContentTypes);
    }

    [Fact]
    public void Every_owned_route_declares_exactly_one_catalog_permission()
    {
        using var services = new ServiceCollection().AddRouting().AddElsaEndpoints().BuildServiceProvider();
        var routes = new TestEndpointRouteBuilder(services);
        Elsa.Workflows.Design.Api.WorkflowsDesignApi.MapWorkflowsDesignApi(routes);

        var manageRoutes = new HashSet<string>(StringComparer.Ordinal)
        {
            "POST design/workflows/templates",
            "POST design/workflows/templates/{templateId}/candidate-validation",
            "POST design/workflows/drafts/{draftId}/candidate-validation",
            "PUT design/workflows/templates/{templateId}",
            "POST design/workflows/templates/{templateId}/delete",
            "POST design/workflows/definitions",
            "PATCH design/workflows/definitions/{definitionId}",
            "DELETE design/workflows/definitions/{definitionId}",
            "DELETE design/workflows/definitions/{definitionId}/permanent",
            "POST design/workflows/definitions/{definitionId}/restore",
            "POST design/workflows/definitions/submit",
            "POST design/workflows/drafts/{draftId}/promote",
            "POST design/workflows/drafts/{draftId}/promotion-preflight",
            "PUT design/workflows/drafts/{draftId}",
            "DELETE design/workflows/drafts/{draftId}",
            "POST design/workflows/versions/ingest",
            "DELETE design/workflows/versions/{versionId}",
            "POST design/workflows/versions/{versionId}/restore",
            "POST design/workflows/folders",
            "POST design/workflows/folders/{folderId}/rename",
            "POST design/workflows/folders/{folderId}/move",
            "DELETE design/workflows/folders/{folderId}",
            "GET design/workflows/folders/{folderId}/deletion-preview",
            "POST design/workflows/folders/{folderId}/delete",
            "POST design/workflows/definitions/move"
        };
        var libraryPermissions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PUT design/workflows/definitions/{definitionId}/organization"] = WorkflowDesignPermissions.AssignTags,
            ["POST design/workflows/tags/bulk"] = WorkflowDesignPermissions.AssignTags,
            ["POST design/workflows/tags"] = WorkflowDesignPermissions.ManageTags,
            ["PUT design/workflows/tags/{tagId}"] = WorkflowDesignPermissions.ManageTags
        };
        var endpoints = routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
        Assert.Equal(63, endpoints.Length);
        foreach (var endpoint in endpoints)
        {
            var method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single();
            var key = $"{method} {endpoint.RoutePattern.RawText}";
            var disposition = Assert.IsType<EndpointSecurityDispositionMetadata>(endpoint.Metadata.GetMetadata<EndpointSecurityDispositionMetadata>());
            var policy = Assert.IsType<PermissionPolicyParseResult>(new PermissionPolicyCodec().Parse(disposition.Value!));
            var permissions = policy.Descriptor!.Permissions;
            Assert.Single(permissions);
            Assert.DoesNotContain(PermissionKey.Normalize(PermissionKey.Wildcard), permissions);
            var expected = libraryPermissions.GetValueOrDefault(key) ??
                (manageRoutes.Contains(key) ? WorkflowDesignPermissions.Manage : WorkflowDesignPermissions.Read);
            Assert.Equal(PermissionKey.Normalize(expected), permissions.Single());
        }
    }

    [Theory]
    [InlineData("GET", "/design/workflows/templates")]
    [InlineData("GET", "/design/workflows/templates/template-00000000000000000000000000000000")]
    [InlineData("POST", "/design/workflows/templates")]
    [InlineData("PUT", "/design/workflows/templates/template-00000000000000000000000000000000")]
    [InlineData("POST", "/design/workflows/templates/template-00000000000000000000000000000000/delete")]
    public async Task Optional_template_routes_return_not_available_when_the_store_is_absent(string method, string route)
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(new HttpMethod(method), route, "{\"name\":\"Example\",\"expectedRevision\":\"r1\",\"content\":{\"state\":{}}}");
        using var response = await host.Client.SendAsync(request);
        await AssertWorkflowDesignProblemAsync(response, HttpStatusCode.NotImplemented);
        Assert.Contains("not supported", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public void Endpoint_metadata_uses_stable_owner_local_names_tags_and_consumed_security()
    {
        using var services = new ServiceCollection().AddRouting().AddElsaEndpoints().BuildServiceProvider();
        var routes = new TestEndpointRouteBuilder(services);
        Elsa.Workflows.Design.Api.WorkflowsDesignApi.MapWorkflowsDesignApi(routes);

        var endpoints = routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
        Assert.All(endpoints, endpoint =>
        {
            Assert.Equal("Elsa.Workflows.Design.Api", endpoint.Metadata.GetMetadata<ITagsMetadata>()?.Tags.Single());
            Assert.StartsWith("ElsaWorkflowsDesignApiEndpoints", endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName, StringComparison.Ordinal);
            Assert.NotEmpty(endpoint.Metadata.GetOrderedMetadata<ProducesResponseTypeMetadata>());
            Assert.NotNull(endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>());
        });
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("trusted-denied", HttpStatusCode.Forbidden)]
    [InlineData("trusted-read", HttpStatusCode.OK)]
    [InlineData("trusted-manage", HttpStatusCode.OK)]
    [InlineData("trusted", HttpStatusCode.OK)]
    [InlineData("external-read", HttpStatusCode.Unauthorized)]
    [InlineData("tenant-allowed", HttpStatusCode.OK)]
    [InlineData("tenant-denied", HttpStatusCode.Forbidden)]
    [InlineData("resource-denied", HttpStatusCode.Forbidden)]
    [InlineData("trusted-no-tenant", HttpStatusCode.Forbidden)]
    [InlineData("wildcard-tenant-denied", HttpStatusCode.Forbidden)]
    [InlineData("wildcard-no-tenant", HttpStatusCode.Forbidden)]
    [InlineData("manage-tenant-denied", HttpStatusCode.Forbidden)]
    [InlineData("manage-no-tenant", HttpStatusCode.Forbidden)]
    [InlineData("manage-resource-denied", HttpStatusCode.Forbidden)]
    [InlineData("wildcard-resource-denied", HttpStatusCode.Forbidden)]
    public async Task Requests_use_the_shared_normalized_permission_evaluator(string? identity, HttpStatusCode expected)
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/design/workflows/definitions");
        if (identity is not null)
            request.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, identity);

        using var response = await host.Client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);

        using var retainedFastEndpointsRequest = new HttpRequestMessage(HttpMethod.Get, DesignRetainedFastEndpointsCanary.Route);
        if (identity is not null)
            retainedFastEndpointsRequest.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, identity);
        using var retainedFastEndpointsResponse = await host.Client.SendAsync(retainedFastEndpointsRequest);
        Assert.Equal(expected, retainedFastEndpointsResponse.StatusCode);

        if (identity == "external-read")
        {
            Assert.Equal(0, host.AuthorizationProbe.EvaluatorCalls);
            Assert.Equal(0, host.AuthorizationProbe.ResourceCalls);
        }
    }

    [Fact]
    public async Task Promotion_preflight_deserializes_and_assesses_the_route_draft()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/design/workflows/drafts/route-draft/promotion-preflight")
        {
            Content = new StringContent("{\"draftId\":\"body-draft\",\"requestedVersion\":\"1.2.0\"}", System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, "trusted-manage");

        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("route-draft", host.Domain.LastDraftReadId);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"requestedVersion\":\"1.2.0\"", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"isReady\":true", body, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.BadRequest)]
    [InlineData("{", HttpStatusCode.BadRequest)]
    public async Task Promotion_preflight_rejects_missing_or_malformed_json_before_handler(string? body, HttpStatusCode expected)
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/design/workflows/drafts/route-draft/promotion-preflight")
        {
            Content = body is null ? null : new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, "trusted-manage");

        using var response = await host.Client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        Assert.Null(host.Domain.LastDraftReadId);
    }

    [Fact]
    public async Task Promotion_preflight_rejects_non_json_content_type_exactly()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/design/workflows/drafts/route-draft/promotion-preflight")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "text/plain")
        };
        request.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, "trusted-manage");

        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Null(host.Domain.LastDraftReadId);
    }

    [Fact]
    public async Task Soft_delete_binds_operation_key_reason_and_route_id()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(HttpMethod.Delete, "/design/workflows/definitions/route-definition",
            "{\"operationKey\":\"soft-op\",\"definitionId\":\"body-definition\",\"reason\":\"cleanup\"}");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("route-definition", host.Domain.LastReadDefinitionId);
        Assert.Equal("soft-op", host.Domain.LastSaveOperationKey);
        Assert.Equal("cleanup", host.Domain.LastSavedDefinition!.DeletedReason);
        Assert.NotNull(host.Domain.LastSavedDefinition.DeletedAt);
    }

    [Fact]
    public async Task Restore_binds_operation_key_and_route_id()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/definitions/route-definition/restore",
            "{\"operationKey\":\"restore-op\",\"definitionId\":\"body-definition\"}");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("route-definition", host.Domain.LastReadDefinitionId);
        Assert.Equal("restore-op", host.Domain.LastSaveOperationKey);
        Assert.Null(host.Domain.LastSavedDefinition!.DeletedAt);
        Assert.Null(host.Domain.LastSavedDefinition.DeletedReason);
    }

    [Fact]
    public async Task Permanent_delete_binds_operation_key_and_route_id()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(HttpMethod.Delete, "/design/workflows/definitions/route-definition/permanent",
            "{\"operationKey\":\"permanent-op\",\"definitionId\":\"body-definition\"}");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("permanent-op", host.Domain.LastDeleteOperationKey);
        Assert.Equal("route-definition", host.Domain.LastDeleteDefinitionId);
    }

    [Theory]
    [InlineData("trusted-delete-409", "must be soft-deleted")]
    [InlineData("trusted-delete-published", "still published in slot")]
    public async Task Permanent_delete_reports_a_refusal_as_a_conflict_with_its_reason(string identity, string reason)
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(HttpMethod.Delete, "/design/workflows/definitions/route-definition/permanent",
            "{\"operationKey\":\"permanent-op\",\"definitionId\":\"body-definition\"}");
        request.Headers.Remove(AuthorizationHost.IdentityHeader);
        request.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, identity);

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(reason, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("route-definition", host.Domain.LastDeleteDefinitionId);
    }

    [Fact]
    public async Task Discard_binds_operation_key_and_route_id()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(HttpMethod.Delete, "/design/workflows/drafts/route-draft",
            "{\"operationKey\":\"discard-op\",\"draftId\":\"body-draft\"}");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("discard-op", host.Domain.LastDiscardOperationKey);
        Assert.Equal("route-draft", host.Domain.LastDiscardDraftId);
    }

    [Fact]
    public async Task Update_binds_operation_key_and_route_id_before_command_dispatch()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(HttpMethod.Patch, "/design/workflows/definitions/route-definition",
            "{\"operationKey\":\"update-op\",\"definitionId\":\"body-definition\",\"name\":\"Updated\"}");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("route-definition", host.Domain.LastReadDefinitionId);
        Assert.Equal("update-op", host.Domain.LastSaveOperationKey);
        Assert.Equal("Updated", host.Domain.LastSavedDefinition!.Name);
    }

    [Fact]
    public async Task Replace_binds_operation_key_and_route_id_before_command_dispatch()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(HttpMethod.Put, "/design/workflows/drafts/route-draft",
            "{\"operationKey\":\"replace-op\",\"draftId\":\"body-draft\",\"state\":{\"activities\":[],\"connections\":[]}}");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("replace-op", host.Domain.LastDraftUpdateOperationKey);
        Assert.Equal("route-draft", host.Domain.LastDraftUpdate!.DraftId);
    }

    [Fact]
    public async Task Submit_binds_and_writes_the_schema_enum_contract()
    {
        await using var host = await AuthorizationHost.StartAsync();
        var body = EnumContractBody;

        using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/definitions/submit", body);
        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        AssertEnumContractState(host.Domain.LastSubmittedState);

        using var responseJson = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var responseState = responseJson.RootElement.GetProperty("version").GetProperty("state");
        var responseRoot = responseState.GetProperty("rootActivity");
        Assert.Equal("setOutput", responseRoot.GetProperty("intrinsic").GetProperty("kind").GetString());
        Assert.Equal("json", responseRoot.GetProperty("inputs")[0].GetProperty("conversion").GetProperty("mode").GetString());
        Assert.Equal("Single", responseRoot.GetProperty("intrinsic").GetProperty("valueType").GetProperty("collectionKind").GetString());
        Assert.Equal("TextValue", responseState.GetProperty("outputs")[0].GetProperty("sourceRepresentation").GetString());

        // Existing Studio authors PascalCase values for the type-attributed enums and enum names
        // for the intrinsic. Reads remain case-insensitive while responses use the schema's new
        // camel-case wire spelling only for the two previously unsupported enum fields.
        var studioBody = body
            .Replace("\"setOutput\"", "\"SetOutput\"", StringComparison.Ordinal)
            .Replace("\"json\"", "\"Json\"", StringComparison.Ordinal)
            .Replace("\"single\"", "\"Single\"", StringComparison.Ordinal)
            .Replace("\"textValue\"", "\"TextValue\"", StringComparison.Ordinal);
        using var studioRequest = LifecycleRequest(HttpMethod.Post, "/design/workflows/definitions/submit", studioBody);
        using var studioResponse = await host.Client.SendAsync(studioRequest);

        Assert.Equal(HttpStatusCode.OK, studioResponse.StatusCode);
        Assert.Equal("application/json", studioResponse.Content.Headers.ContentType?.MediaType);
        AssertEnumContractState(host.Domain.LastSubmittedState);
        using var studioJson = JsonDocument.Parse(await studioResponse.Content.ReadAsStringAsync());
        Assert.Equal(responseState.GetRawText(), studioJson.RootElement.GetProperty("version").GetProperty("state").GetRawText());
    }

    [Theory]
    [InlineData("\"kind\": \"setOutput\"", "\"kind\": \"not-a-kind\"")]
    [InlineData("\"mode\": \"json\"", "\"mode\": \"not-a-mode\"")]
    public async Task Submit_rejects_invalid_enum_values_before_dispatch(string expected, string replacement)
    {
        await using var host = await AuthorizationHost.StartAsync();
        var body = EnumContractBody.Replace(expected, replacement, StringComparison.Ordinal);
        using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/definitions/submit", body);

        using var response = await host.Client.SendAsync(request);

        await AssertWorkflowDesignProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Null(host.Domain.LastSubmittedState);
    }

    [Fact]
    public async Task Submit_denies_an_unauthorized_identity_before_dispatch()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/definitions/submit", EnumContractBody);
        request.Headers.Remove(AuthorizationHost.IdentityHeader);
        request.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, "trusted-denied");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Null(host.Domain.LastSubmittedState);
    }

    /// <summary>
    /// Binding a connection in a workflow is authorized by <c>workflows/design:manage</c> alone: the connection
    /// validator asks no one, so every viewer sees the same findings. Every Workflow Design route that writes drafts or
    /// versions, or promotes a draft, and so could carry a connection binding, must therefore refuse a reader before it
    /// dispatches.
    /// </summary>
    [Theory]
    [InlineData("POST", "/design/workflows/definitions")]
    [InlineData("POST", "/design/workflows/definitions/submit")]
    [InlineData("PUT", "/design/workflows/drafts/route-draft")]
    [InlineData("POST", "/design/workflows/drafts/route-draft/promote")]
    [InlineData("POST", "/design/workflows/drafts/route-draft/promotion-preflight")]
    [InlineData("POST", "/design/workflows/versions/ingest")]
    [InlineData("POST", "/design/workflows/versions/route-version/restore")]
    public async Task A_reader_cannot_write_or_promote_workflow_state(string method, string route)
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(new HttpMethod(method), route, "{}");
        request.Headers.Remove(AuthorizationHost.IdentityHeader);
        request.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, "trusted-read");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(host.Domain.LastSavedDefinition);
        Assert.Null(host.Domain.LastSubmittedState);
        Assert.Null(host.Domain.LastDraftUpdate);
        Assert.Null(host.Domain.LastDraftReadId);
        Assert.Null(host.Domain.LastPromoteDraftId);
    }

    [Fact]
    public async Task Submit_round_trips_every_schema_intrinsic_and_conversion_enum_value()
    {
        await using var host = await AuthorizationHost.StartAsync();

        foreach (var kind in new[] { "set", "merge", "reduce", "return", "control", "setCorrelationId", "setInstanceName", "setOutput", "finish" })
            await AssertRoundTripAsync(kind, "auto");

        foreach (var mode in new[] { "auto", "none", "json", "xml", "profile" })
            await AssertRoundTripAsync("setOutput", mode);

        async Task AssertRoundTripAsync(string kind, string mode)
        {
            var intrinsic = new Dictionary<string, object?> { ["kind"] = kind };
            if (kind is not ("control" or "finish"))
                intrinsic["valueType"] = new { alias = "String", collectionKind = "single" };
            if (kind is "set" or "merge" or "reduce")
                intrinsic["variable"] = new { referenceKey = "target", declaringScopeId = "workflow" };

            var payload = new
            {
                name = "Enum contract",
                state = new
                {
                    rootActivity = new
                    {
                        nodeId = "root",
                        activityVersionId = "activity-version",
                        inputs = new[]
                        {
                            new
                            {
                                referenceKey = "input",
                                value = new { value = "value" },
                                conversion = new { mode }
                            }
                        },
                        outputs = Array.Empty<object>(),
                        intrinsic
                    }
                }
            };
            var body = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/definitions/submit", body);
            using var response = await host.Client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            using var responseJson = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var responseRoot = responseJson.RootElement.GetProperty("version").GetProperty("state").GetProperty("rootActivity");
            Assert.Equal(kind, responseRoot.GetProperty("intrinsic").GetProperty("kind").GetString());
            Assert.Equal(mode, responseRoot.GetProperty("inputs")[0].GetProperty("conversion").GetProperty("mode").GetString());
        }
    }

    [Fact]
    public async Task Promote_binds_operation_key_and_route_id_before_command_dispatch()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/drafts/route-draft/promote",
            "{\"operationKey\":\"promote-op\",\"draftId\":\"body-draft\",\"requestedVersion\":\"1.2.0\"}");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("promote-op", host.Domain.LastPromoteOperationKey);
        Assert.Equal("route-draft", host.Domain.LastPromoteDraftId);
        Assert.Equal("1.2.0", host.Domain.LastPromoteRequestedVersion);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotImplemented)]
    [InlineData(true, HttpStatusCode.OK)]
    public async Task Inspection_is_optional_and_returns_only_execution_evidence(bool enabled, HttpStatusCode expected)
    {
        await using var host = await AuthorizationHost.StartAsync(services =>
        {
            if (enabled) services.AddScoped<Core.Composition.IActivityComposition, InspectionFixture>();
        });
        using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/activities/inspect", """
            {"activity":{"nodeId":"timer","activityVersionId":"timer-v1","inputs":[{"referenceKey":"text",
              "value":{"expressionType":"Literal","value":"private input"}}],"outputs":[]}}
            """);
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private input", body);
        if (!enabled) return;
        using var document = JsonDocument.Parse(body);
        var characteristic = Assert.Single(document.RootElement.GetProperty("characteristics").EnumerateArray());
        Assert.Equal("Yes", characteristic.GetProperty("answer").GetString());
        var step = Assert.Single(characteristic.GetProperty("steps").EnumerateArray());
        Assert.Equal("timer", step.GetProperty("nodeId").GetString());
        Assert.Equal("Example", step.GetProperty("claims")[0].GetProperty("provider").GetString());
    }

    [Theory]
    [InlineData(false, false, HttpStatusCode.NotImplemented)]
    [InlineData(true, false, HttpStatusCode.OK)]
    [InlineData(true, true, HttpStatusCode.BadRequest)]
    public async Task Placement_is_optional_and_refuses_duplicate_candidates(bool enabled, bool duplicate, HttpStatusCode expected)
    {
        await using var host = await AuthorizationHost.StartAsync(services =>
        {
            if (enabled) services.AddScoped<Core.Composition.IActivityPlacement, InspectionFixture>();
        });
        var node = new { nodeId = "candidate", activityVersionId = "v1", inputs = Array.Empty<object>(), outputs = Array.Empty<object>() };
        var body = JsonSerializer.Serialize(new { path = Array.Empty<object>(), candidates = duplicate ? new[] { node, node } : new[] { node } });
        using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/activities/placement", body);
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.OK)
        {
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Contains("candidate", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Inspection_refuses_missing_argument_lists_before_analysis()
    {
        await using var host = await AuthorizationHost.StartAsync(services =>
            services.AddScoped<Core.Composition.IActivityComposition, InspectionFixture>());
        using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/activities/inspect", """
            {"activity":{"nodeId":"timer","activityVersionId":"timer-v1","outputs":[]}}
            """);
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("MalformedArgumentList", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Activity_options_binds_route_activity_and_input_keys_before_provider_invocation()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = LifecycleRequest(HttpMethod.Post, "/design/workflows/activities/route-activity/inputs/route-input/options",
            "{\"activityVersionId\":\"body-activity\",\"inputName\":\"body-input\",\"nodeId\":\"node\",\"workflowState\":{\"rootActivity\":{\"nodeId\":\"node\",\"activityVersionId\":\"route-activity\",\"children\":[]}}}");

        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("route-activity", host.ActivityStore.LastVersionId);
        Assert.Equal("route-input", host.ActivityProvider.Context!.Input.Name);
        Assert.Equal("route-activity", host.ActivityProvider.Context.Activity.ActivityVersionId);
    }

    [Theory]
    [InlineData("DELETE", "/design/workflows/definitions/route-definition")]
    [InlineData("POST", "/design/workflows/definitions/route-definition/restore")]
    [InlineData("DELETE", "/design/workflows/definitions/route-definition/permanent")]
    [InlineData("DELETE", "/design/workflows/drafts/route-draft")]
    public async Task Lifecycle_commands_preserve_missing_body_dispositions_and_dispatch(string method, string route)
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        request.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, "trusted-manage");

        var response = await host.Client.SendAsync(request);

        var expectedStatus = method == "DELETE"
            ? HttpStatusCode.NoContent
            : route.Contains("/restore", StringComparison.Ordinal) ? HttpStatusCode.UnsupportedMediaType : HttpStatusCode.BadRequest;
        Assert.Equal(expectedStatus, response.StatusCode);
        if (method == "DELETE")
        {
            if (route.Contains("permanent", StringComparison.Ordinal))
                Assert.Equal("route-definition", host.Domain.LastDeleteDefinitionId);
            else if (route.Contains("drafts", StringComparison.Ordinal))
                Assert.Equal("route-draft", host.Domain.LastDiscardDraftId);
            else
                Assert.Equal("route-definition", host.Domain.LastReadDefinitionId);
        }
        else
        {
            Assert.Null(host.Domain.LastDiscardDraftId);
            Assert.Null(host.Domain.LastReadDefinitionId);
        }
    }

    [Fact]
    public async Task Lifecycle_commands_reject_malformed_json_but_dispatch_delete_non_json()
    {
        await using var host = await AuthorizationHost.StartAsync();
        using var malformed = LifecycleRequest(HttpMethod.Delete, "/design/workflows/definitions/route-definition", "{");
        using var malformedResponse = await host.Client.SendAsync(malformed);
        Assert.Equal(HttpStatusCode.BadRequest, malformedResponse.StatusCode);
        Assert.Null(host.Domain.LastReadDefinitionId);

        using var nonJson = LifecycleRequest(HttpMethod.Delete, "/design/workflows/drafts/route-draft", "{}", "text/plain");
        using var nonJsonResponse = await host.Client.SendAsync(nonJson);
        Assert.Equal(HttpStatusCode.NoContent, nonJsonResponse.StatusCode);
        Assert.Equal("route-draft", host.Domain.LastDiscardDraftId);
    }

    private static HttpRequestMessage LifecycleRequest(HttpMethod method, string route, string body, string contentType = "application/json")
    {
        var request = new HttpRequestMessage(method, route)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, contentType)
        };
        request.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, "trusted-manage");
        return request;
    }

    private static void AssertEnumContractState(WorkflowDefinitionState? submittedState)
    {
        var state = Assert.IsType<WorkflowDefinitionState>(submittedState);
        Assert.Equal(AuthoredWorkflowIntrinsicKind.SetOutput, state.RootActivity!.Intrinsic!.Kind);
        Assert.Equal(AuthoredValueConversionMode.Json, state.RootActivity.Inputs.Single().Conversion!.Mode);
        Assert.Equal(Elsa.Primitives.Models.CollectionKind.Single, state.RootActivity.Intrinsic.ValueType!.CollectionKind);
        Assert.Equal(Elsa.Primitives.Models.ValueRepresentation.TextValue, state.Outputs.Single().SourceRepresentation);
    }

    private static async Task AssertWorkflowDesignProblemAsync(HttpResponseMessage response, HttpStatusCode expectedStatus)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var problem = document.RootElement;
        Assert.Equal((int)expectedStatus, problem.GetProperty("statusCode").GetInt32());
        Assert.Equal("One or more errors occurred!", problem.GetProperty("message").GetString());
        Assert.True(problem.GetProperty("errors").EnumerateObject().Any());
    }

    internal sealed class AuthorizationHost(IHost host) : IAsyncDisposable
    {
        public IServiceProvider Services => host.Services;
        public const string IdentityHeader = "X-Workflow-Design-Identity";
        public HttpClient Client { get; } = host.GetTestClient();
        public ContractActivityVersionStore ActivityStore { get; } = host.Services.GetRequiredService<ContractActivityVersionStore>();
        public ContractActivityOptionsProvider ActivityProvider { get; } = host.Services.GetRequiredService<ContractActivityOptionsProvider>();
        public AuthorizationProbe AuthorizationProbe { get; } = host.Services.GetRequiredService<AuthorizationProbe>();
        public DefinitionDomainFakes Domain { get; } = host.Services.GetRequiredService<DefinitionDomainFakes>();

        public static async Task<AuthorizationHost> StartAsync(Action<IServiceCollection>? configure = null,
            Action<WorkflowsDesignApiFeature>? configureFeature = null)
        {
            var host = new HostBuilder()
                .ConfigureWebHost(webHost =>
                {
                    webHost.UseTestServer();
                    webHost.ConfigureServices(services =>
                    {
                        services.AddRouting();
                        services.AddHttpContextAccessor();
                        services.AddAuthentication(AuthenticationHandler.SchemeName)
                            .AddScheme<AuthenticationSchemeOptions, AuthenticationHandler>(AuthenticationHandler.SchemeName, _ => { });
                        services.AddAuthorization();
                        services.AddSingleton<AuthorizationProbe>();
                        services.AddScoped<IPermissionResourceHandler, DesignResourcePermissionHandler>();
                        services.AddSingleton<ContractActivityVersionStore>();
                        services.AddSingleton<IActivityDefinitionVersionStore>(services => services.GetRequiredService<ContractActivityVersionStore>());
                        services.AddSingleton<IActivityStructureService, ContractActivityStructureService>();
                        services.AddSingleton<ContractActivityOptionsProvider>();
                        services.AddSingleton<IActivityInputOptionsProvider>(services => services.GetRequiredService<ContractActivityOptionsProvider>());
                        services.AddOpenApi();
                        services.AddFoundationIdentityAbstractions(options =>
                            options.NormalizedAuthenticationTypes = new HashSet<string>([AuthenticationHandler.SchemeName], StringComparer.Ordinal));
                        var feature = new WorkflowsDesignApiFeature();
                        configureFeature?.Invoke(feature);
                        feature.ConfigureServices(services);
                        services.ReplacePermissionEvaluator<RecordingPermissionEvaluator>();
                        // No mediator senders: every Workflows Design route now owns its handling.
                        DefinitionDomainFakes.Register(services);
                        // The credential-literal admission the state-writing routes take, as the feature's
                        // DependsOn composes it, judging against an activity catalog that declares a credential input.
                        new Elsa.Events.EventsFeature().ConfigureServices(services);
                        new Elsa.Workflows.Design.Validations.WorkflowDesignValidationsFeature().ConfigureServices(services);
                        services.AddSingleton<IActivityDefinitionLookup>(CredentialLiteralTestSupport.Catalog());
                        services.AddFastEndpoints(options => options.Assemblies = [typeof(DesignRetainedFastEndpointsCanary).Assembly]);
                        configure?.Invoke(services);
                    });
                    webHost.Configure(app =>
                    {
                        app.UseRouting();
                        app.UseAuthentication();
                        app.UseAuthorization();
                        app.UseEndpoints(endpoints =>
                        {
                            endpoints.MapFastEndpoints(config => config.Security.PermissionsClaimType = IdentityClaimTypes.Permission);
                            WorkflowsDesignApi.MapWorkflowsDesignApi(endpoints);
                        });
                    });
                })
                .Build();
            await host.StartAsync();
            return new AuthorizationHost(host);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await host.StopAsync();
            host.Dispose();
        }
    }

    private sealed class AuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : Microsoft.AspNetCore.Authentication.AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "WorkflowDesignContract";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = Request.Headers[AuthorizationHost.IdentityHeader].ToString();
            if (string.IsNullOrWhiteSpace(identity))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>();
            if (identity.StartsWith("library-", StringComparison.Ordinal))
            {
                claims.Add(new Claim(IdentityClaimTypes.Normalized, "v1"));
                claims.Add(new Claim(IdentityClaimTypes.TenantId, "tenant-design"));
                claims.Add(new Claim(IdentityClaimTypes.Permission, WorkflowDesignPermissions.Read));
                if (identity != "library-no-subject")
                    claims.Add(new Claim(ClaimTypes.NameIdentifier, identity == "library-read-other" ? "user-b" : "user-a"));
                if (identity == "library-all") claims.Add(new Claim(IdentityClaimTypes.Permission, PermissionKey.Wildcard));
                if (identity == "library-assign") claims.Add(new Claim(IdentityClaimTypes.Permission, WorkflowDesignPermissions.AssignTags));
                if (identity == "library-catalog") claims.Add(new Claim(IdentityClaimTypes.Permission, WorkflowDesignPermissions.ManageTags));
                if (identity == "library-share") claims.Add(new Claim(IdentityClaimTypes.Permission, WorkflowDesignPermissions.ShareViews));
            }
            else if (identity == "external-read")
            {
                claims.Add(new Claim(IdentityClaimTypes.Normalized, "v1"));
                claims.Add(new Claim(IdentityClaimTypes.Provider, "external"));
                claims.Add(new Claim(IdentityClaimTypes.Permission, "external/workflows/design:read"));
            }
            else if (identity == "trusted-denied")
            {
                claims.Add(new Claim(IdentityClaimTypes.Normalized, "v1"));
                claims.Add(new Claim(IdentityClaimTypes.Permission, "workflows/design:other"));
            }
            else if (identity is "trusted" or "trusted-read" or "trusted-manage" or "trusted-delete-409" or "trusted-delete-published" or "tenant-allowed" or "tenant-denied" or "resource-denied" or "trusted-no-tenant" or "wildcard-tenant-denied" or "wildcard-no-tenant" or "manage-tenant-denied" or "manage-no-tenant" or "manage-resource-denied" or "wildcard-resource-denied")
            {
                claims.Add(new Claim(IdentityClaimTypes.Normalized, "v1"));
                claims.Add(new Claim(IdentityClaimTypes.Permission,
                    identity is "trusted" or "wildcard-tenant-denied" or "wildcard-no-tenant" or "wildcard-resource-denied" ? PermissionKey.Wildcard : identity is "trusted-manage" or "trusted-delete-409" or "trusted-delete-published" or "manage-tenant-denied" or "manage-no-tenant" or "manage-resource-denied" ? WorkflowDesignPermissions.Manage : WorkflowDesignPermissions.Read));
                if (identity is not ("trusted-no-tenant" or "wildcard-no-tenant" or "manage-no-tenant"))
                    claims.Add(new Claim(IdentityClaimTypes.TenantId, identity is "tenant-denied" or "wildcard-tenant-denied" or "manage-tenant-denied" ? "tenant-other" : "tenant-design"));
                if (identity is "resource-denied" or "manage-resource-denied" or "wildcard-resource-denied")
                    claims.Add(new Claim("elsa.design.resource", "deny"));
            }
            else
                claims.Add(new Claim(IdentityClaimTypes.Normalized, "v1"));

            var authenticationType = identity == "external-read" ? "ExternalUntrusted" : SchemeName;
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType)), SchemeName)));
        }
    }

}

internal sealed class AuthorizationProbe
{
    public int EvaluatorCalls { get; set; }
    public int ResourceCalls { get; set; }
}

internal sealed class RecordingPermissionEvaluator(AuthorizationProbe probe) : IPermissionEvaluator
{
    private readonly ClaimsPermissionEvaluator inner = new();

    public ValueTask<PermissionEvaluationResult> EvaluateAsync(
        PermissionEvaluationContext context,
        CancellationToken cancellationToken = default)
    {
        probe.EvaluatorCalls++;
        return inner.EvaluateAsync(context, cancellationToken);
    }
}

internal sealed class ContractActivityVersionStore : IActivityDefinitionVersionStore
{
    public string? LastVersionId { get; private set; }

    public Task<ActivityDefinitionVersion> GetAsync(string versionId, CancellationToken cancellationToken = default)
    {
        LastVersionId = versionId;
        var input = new InputDefinition("route-input", "route-input", new("String"), null, "Route input", null, false,
            UISpecifications: JsonSerializer.SerializeToElement(new { optionsProvider = new { key = "contract-options" } }));
        return Task.FromResult(new ActivityDefinitionVersion("1.0.0", "contract-definition") { Id = versionId, Inputs = [input] });
    }

    public Task<ActivityDefinitionVersion> GetWithDefinitionAsync(string versionId, CancellationToken cancellationToken = default) => GetAsync(versionId, cancellationToken);
    public Task<ActivityDefinitionVersion?> FindByDefinitionAndSortKeyAsync(string definitionId, string semVerSortKey, CancellationToken cancellationToken = default) => Task.FromResult<ActivityDefinitionVersion?>(null);
    public Task<IReadOnlyList<ActivityDefinitionVersion>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityDefinitionVersion>>([]);
    public Task<IReadOnlyList<ActivityDefinitionVersion>> ListByDefinitionIdsAsync(IEnumerable<string> definitionIds, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityDefinitionVersion>>([]);
    public Task<IReadOnlyList<ActivityDefinitionVersion>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityDefinitionVersion>>([]);
}

internal sealed class ContractActivityStructureService : IActivityStructureService
{
    public IReadOnlyCollection<ActivityChildProjection> ProjectChildren(ActivityNode activity) => [];
    public ActivityNode ReplaceChildren(ActivityNode activity, IReadOnlyCollection<ActivityChildProjection> childProjections) => activity;
    public ActivityNodeStructure? CompileExecutableStructure(ActivityNode activity) => null;
    public IReadOnlyCollection<VariableDefinition> ProjectScopedVariables(ActivityNode activity) => [];
    public bool SupportsScopedVariables(ActivityNode activity) => false;
}

internal sealed class ContractActivityOptionsProvider : IActivityInputOptionsProvider
{
    public string Key => "contract-options";
    public ActivityInputOptionsContext? Context { get; private set; }

    public ValueTask<IReadOnlyList<ActivityInputOption>> GetOptionsAsync(ActivityInputOptionsContext context, CancellationToken cancellationToken = default)
    {
        Context = context;
        return ValueTask.FromResult<IReadOnlyList<ActivityInputOption>>([new("Route option", "route")]);
    }
}

internal sealed class DesignResourcePermissionHandler : IPermissionResourceHandler
{
    public DesignResourcePermissionHandler(AuthorizationProbe probe) => this.probe = probe;

    private readonly AuthorizationProbe probe;

    public ValueTask<PermissionEvaluationResult?> EvaluateAsync(
        PermissionEvaluationContext context,
        CancellationToken cancellationToken = default)
    {
        probe.ResourceCalls++;
        var tenant = context.TenantId;
        var resource = context.Principal.FindFirst("elsa.design.resource")?.Value;
        return ValueTask.FromResult<PermissionEvaluationResult?>(tenant != "tenant-design" || resource == "deny"
            ? PermissionEvaluationResult.Denied("The design resource or tenant denied the request.")
            : null);
    }
}

public sealed class DesignRetainedFastEndpointsCanary : ElsaEndpointWithoutRequest<string>
{
    public const string Route = "/design/retained-fe-canary";

    public override void Configure()
    {
        Get(Route);
        ConfigurePermissions(WorkflowDesignPermissions.Read);
    }

    public override Task HandleAsync(CancellationToken cancellationToken) =>
        Send.OkAsync("retained-fe", cancellationToken);
}
