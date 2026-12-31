using Elsa.Api.AspNetCore;
using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using System.Net;
using System.Net.Http.Json;

namespace Elsa.Decisions.Api.Tests;

public sealed class DecisionEndpointContractTests
{
    [Fact]
    public async Task Each_decision_route_keeps_its_operation_permission_and_success_contract()
    {
        await using var fixture = await ApiFixture.Create();
        var routes = fixture.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/decisions", StringComparison.Ordinal) == true)
            .ToDictionary(endpoint => (Assert.Single(endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods),
                endpoint.RoutePattern.RawText!));

        Check("GET", "/decisions", "DecisionsList", DecisionPermissions.Read, typeof(DecisionAssetsResponse));
        Check("GET", "/decisions/recycle-bin", "DecisionsRecycleBin", DecisionPermissions.Read, typeof(DecisionAssetsResponse));
        Check("POST", "/decisions", "DecisionsCreate", DecisionPermissions.Manage, typeof(DecisionAssetView));
        Check("GET", "/decisions/{id}", "DecisionsGet", DecisionPermissions.Read, typeof(DecisionAssetView));
        Check("PUT", "/decisions/{id}", "DecisionsUpdate", DecisionPermissions.Manage, typeof(DecisionAssetView));
        Check("POST", "/decisions/{id}/validate", "DecisionsValidate", DecisionPermissions.Manage, typeof(DecisionValidation));
        Check("POST", "/decisions/{id}/publish", "DecisionsPublish", DecisionPermissions.Publish, typeof(DecisionVersionView));
        Check("POST", "/decisions/{id}/unpublish", "DecisionsUnpublish", DecisionPermissions.Publish, typeof(DecisionWriteConfirmation));
        Check("POST", "/decisions/{id}/recycle", "DecisionsRecycle", DecisionPermissions.Manage, typeof(DecisionWriteConfirmation));
        Check("POST", "/decisions/{id}/restore", "DecisionsRestore", DecisionPermissions.Manage, typeof(DecisionWriteConfirmation));
        Check("POST", "/decisions/{id}/purge", "DecisionsPurge", DecisionPermissions.Manage, typeof(DecisionWriteConfirmation));
        Check("GET", "/decisions/{id}/versions", "DecisionVersions", DecisionPermissions.Read, typeof(DecisionVersionsResponse));
        Check("GET", "/decisions/{id}/versions/{versionId}", "DecisionVersion", DecisionPermissions.Read, typeof(DecisionVersionView));
        Check("POST", "/decisions/{id}/clone-to-draft", "DecisionsClone", DecisionPermissions.Manage, typeof(DecisionAssetView));
        Check("POST", "/decisions/{id}/evaluate", "DecisionsEvaluate", DecisionPermissions.Evaluate, typeof(DecisionEvaluation));
        Check("GET", "/decisions/{id}/export", "DecisionsExport", DecisionPermissions.Source, typeof(string), "application/xml");
        Check("GET", "/decisions/{id}/cases", "DecisionCases", DecisionPermissions.Test, typeof(DecisionCasesResponse));
        Check("POST", "/decisions/{id}/cases", "DecisionCaseCreate", DecisionPermissions.Test, typeof(DecisionCaseView));
        Check("PUT", "/decisions/{id}/cases/{caseId}", "DecisionCaseUpdate", DecisionPermissions.Test, typeof(DecisionCaseView));
        Check("DELETE", "/decisions/{id}/cases/{caseId}", "DecisionCaseDelete", DecisionPermissions.Test);
        Check("POST", "/decisions/{id}/test", "DecisionTest", DecisionPermissions.Test, typeof(DecisionTestReceipt));
        Check("GET", "/decisions/{id}/runs", "DecisionRuns", DecisionPermissions.History, typeof(DecisionRunsResponse));
        Check("GET", "/decisions/{id}/runs/{runId}", "DecisionRun", DecisionPermissions.History, typeof(DecisionTestReceipt));
        Check("DELETE", "/decisions/{id}/runs/{runId}", "DecisionRunDelete", DecisionPermissions.History);
        Assert.Empty(routes);

        void Check(string method, string path, string operation, string permission, Type? response = null, string contentType = "application/json")
        {
            Assert.True(routes.Remove((method, path), out var route), $"Missing {method} {path}");
            var metadata = route.Metadata;
            Assert.Equal("Elsa.Decisions.Api", metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId);
            Assert.Equal("ElsaDecisionsApiEndpoints" + operation, metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName);
            var security = Assert.Single(metadata.GetOrderedMetadata<EndpointSecurityDispositionMetadata>());
            Assert.Equal(EndpointSecurityDispositionKind.Permission, security.Kind);
            var policy = new PermissionPolicyCodec().Parse(security.Value!);
            Assert.Equal(PermissionKey.Normalize(permission), Assert.Single(policy.Descriptor!.Permissions));
            Assert.Null(metadata.GetMetadata<IAllowAnonymous>());
            var success = Assert.Single(metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(),
                item => item.StatusCode is >= 200 and < 300);
            Assert.Equal(response is null ? StatusCodes.Status204NoContent : StatusCodes.Status200OK, success.StatusCode);
            Assert.Equal(response ?? typeof(void), success.Type);
            if (response is not null)
                Assert.Contains(contentType, success.ContentTypes);
        }
    }

    [Fact]
    public async Task Deleting_a_saved_case_does_not_remove_its_run_and_both_deletes_return_no_content()
    {
        await using var fixture = await ApiFixture.Create();
        var asset = await fixture.CreateAsset();
        var path = $"/decisions/{asset.Id}";
        using var created = await fixture.Send(HttpMethod.Post, path + "/cases",
            new SaveDecisionCaseRequest("save", "Small order", ApiFixture.Input("950"), "Success", ApiFixture.Expected("Automatic")));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var saved = (await created.Content.ReadFromJsonAsync<DecisionCaseView>())!;

        using var tested = await fixture.Send(HttpMethod.Post, path + "/test",
            new TestDecisionRequest("test", asset.SourceHash, [new(saved.Id, saved.Revision)], asset.Revision));
        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        var run = (await tested.Content.ReadFromJsonAsync<DecisionTestReceipt>())!;
        Assert.True(run.Passed);

        var deleteCase = $"{path}/cases/{saved.Id}?operationId=delete-case";
        using var missingRevision = await fixture.Send(HttpMethod.Delete, deleteCase);
        Assert.Equal(HttpStatusCode.BadRequest, missingRevision.StatusCode);
        using var removed = await fixture.Send(HttpMethod.Delete, $"{deleteCase}&expectedRevision={Uri.EscapeDataString(saved.Revision)}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Empty(await removed.Content.ReadAsByteArrayAsync());
        using var cases = await fixture.Send(HttpMethod.Get, path + "/cases");
        Assert.Empty((await cases.Content.ReadFromJsonAsync<DecisionCasesResponse>())!.Items);

        var runPath = $"{path}/runs/{run.Id}";
        using var history = await fixture.Send(HttpMethod.Get, runPath);
        Assert.Equal(run.Id, (await history.Content.ReadFromJsonAsync<DecisionTestReceipt>())!.Id);
        using var deleted = await fixture.Send(HttpMethod.Delete, runPath + "?operationId=delete-run");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await deleted.Content.ReadAsByteArrayAsync());
        using var runs = await fixture.Send(HttpMethod.Get, path + "/runs");
        Assert.Empty((await runs.Content.ReadFromJsonAsync<DecisionRunsResponse>())!.Items);
    }
}
