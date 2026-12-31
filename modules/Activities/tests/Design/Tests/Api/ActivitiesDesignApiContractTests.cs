using Elsa.Activities.Design.Tests.Api.Support;
using Elsa.Api.AspNetCore;
using Elsa.Api.Compatibility.Testing.Manifests;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Design.Tests.Api;

/// <summary>
/// Real-host contract gate: the production mapper hosted by <see cref="ActivitiesDesignMinimalApiHost"/>
/// must publish exactly the reviewed operations with stable metadata.
/// </summary>
public sealed class ActivitiesDesignApiContractTests
{
    private const string OwnerId = "Elsa.Activities.Design.Api";
    private const string OperationPrefix = "ElsaActivitiesDesignApiEndpoints";

    private static readonly IReadOnlyDictionary<string, string?> RequestTypes = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["Availability.GetSettings"] = "Elsa.Activities.Design.Api.Requests.GetActivityAvailabilitySettings",
        ["Availability.ListDiagnostics"] = null,
        ["Availability.SaveSettings"] = "Elsa.Activities.Design.Api.Commands.SaveActivityAvailabilitySettings",
        ["AuthoringCapabilities.Get"] = null,
        ["Catalog.List"] = "Elsa.Activities.Design.Api.Requests.ListActivityAuthoringCatalog",
        ["Definitions.Add"] = "Elsa.Activities.Design.Api.Commands.CreateReusableActivityDefinitionRequest",
        ["Definitions.PreviewFork"] = "Elsa.Activities.Design.Api.Commands.PreviewReusableActivityFork",
        ["Definitions.List"] = "Elsa.Activities.Design.Api.Commands.ListReusableActivityDefinitions",
        ["Definitions.Get"] = "Elsa.Activities.Design.Api.Commands.GetReusableActivityDefinition",
        ["Definitions.Update"] = "Elsa.Activities.Design.Api.Commands.UpdateReusableActivityDefinition",
        ["Definitions.Restore"] = "Elsa.Activities.Design.Api.Commands.RestoreReusableActivityDefinition",
        ["Definitions.Recommendation"] = "Elsa.Activities.Design.Api.Commands.SetRecommendedReusableActivityVersion",
        ["Definitions.Picker"] = "Elsa.Activities.Design.Api.Requests.ListRecommendedActivityDefinitions",
        ["Definitions.ListDrafts"] = "Elsa.Activities.Design.Api.Commands.ListReusableActivityDrafts",
        ["Definitions.AddDraft"] = "Elsa.Activities.Design.Api.Commands.CreateReusableActivityDraftBody",
        ["Definitions.ListVersions"] = "Elsa.Activities.Design.Api.Commands.ListReusableActivityVersions",
        ["Drafts.Get"] = "Elsa.Activities.Design.Api.Commands.GetReusableActivityDraft",
        ["Drafts.Replace"] = "Elsa.Activities.Design.Api.Commands.ReplaceReusableActivityDraftRequest",
        ["Drafts.UpdatePresentation"] = "Elsa.Activities.Design.Api.Commands.UpdateReusableActivityDraftPresentation",
        ["Drafts.ConflictCopy"] = "Elsa.Activities.Design.Api.Commands.DraftConflictCopyRequest",
        ["Drafts.Validate"] = "Elsa.Activities.Design.Api.Commands.ValidateReusableActivityDraft",
        ["Drafts.MigrateProvider"] = "Elsa.Activities.Design.Api.Commands.MigrateReusableActivityDraft",
        ["Drafts.ProposeContract"] = "Elsa.Activities.Design.Api.Commands.ProposeReusableActivityContract",
        ["Drafts.ApplyContractProposal"] = "Elsa.Activities.Design.Api.Commands.ApplyReusableActivityContractProposal",
        ["Drafts.Discard"] = "Elsa.Activities.Design.Api.Commands.DiscardReusableActivityDraft",
        ["Drafts.Diff"] = "Elsa.Activities.Design.Api.Requests.PreviewActivityDraftDiff",
        ["Forks.Apply"] = "Elsa.Activities.Design.Api.Commands.ApplyReusableActivityFork",
        ["Forks.GetStatus"] = "Elsa.Activities.Design.Api.Commands.GetReusableActivityForkStatus",
        ["Versions.Dependencies"] = "Elsa.Activities.Design.Api.Requests.GetActivityDependencies",
        ["Versions.Diff"] = "Elsa.Activities.Design.Api.Requests.CompareActivityVersions",
        ["Versions.Export"] = "Elsa.Activities.Design.Api.Requests.ExportReusableActivityVersion",
        ["Versions.Get"] = "Elsa.Activities.Design.Api.Commands.GetReusableActivityVersion",
        ["Versions.Retire"] = "Elsa.Activities.Design.Api.Commands.RetireReusableActivityVersion",
        ["Versions.Restore"] = "Elsa.Activities.Design.Api.Commands.RestoreReusableActivityVersion",
        ["Versions.Revoke"] = "Elsa.Activities.Design.Api.Commands.RevokeReusableActivityVersion",
        ["UpgradePlans.Create"] = "Elsa.Activities.Design.Api.Commands.CreateActivityUpgradePlan",
        ["UpgradePlans.Get"] = "Elsa.Activities.Design.Api.Requests.GetActivityUpgradePlan",
        ["UpgradePlans.Apply"] = "Elsa.Activities.Design.Api.Commands.ApplyActivityUpgradePlan",
        ["UpgradePlans.GetReceipt"] = "Elsa.Activities.Design.Api.Requests.GetActivityUpgradeApplyReceipt",
        ["UpgradePlans.Refresh"] = "Elsa.Activities.Design.Api.Commands.RefreshActivityUpgradePlan"
    };

    private static readonly IReadOnlyDictionary<string, string> ResponseTypes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Availability.GetSettings"] = "Elsa.Activities.Design.Core.Models.ActivityAvailabilitySettings",
        ["Availability.ListDiagnostics"] = "Elsa.Activities.Design.Core.Models.ActivityAvailabilityDiagnostics",
        ["Availability.SaveSettings"] = "Elsa.Activities.Design.Core.Models.ActivityAvailabilitySettings",
        ["AuthoringCapabilities.Get"] = "Elsa.Activities.Design.Api.Models.ActivityAuthoringCapabilitiesView",
        ["Catalog.List"] = "Elsa.Activities.Design.Api.Models.ActivityAuthoringCatalogView",
        ["Definitions.Add"] = "Elsa.Activities.Design.Api.Models.ReusableActivityDefinitionMutationView",
        ["Definitions.PreviewFork"] = "Elsa.Activities.Design.Api.Models.ActivityForkPreviewView",
        ["Definitions.List"] = "Elsa.Activities.Design.Api.Models.ActivityManagementPageView`1",
        ["Definitions.Get"] = "Elsa.Activities.Design.Api.Models.ReusableActivityDefinitionManagementView",
        ["Definitions.Update"] = "Elsa.Activities.Design.Api.Models.ActivityDefinitionIdentityView",
        ["Definitions.Restore"] = "System.Void",
        ["Definitions.Recommendation"] = "Elsa.Activities.Design.Api.Models.ActivityDefinitionRecommendationView",
        ["Definitions.Picker"] = "Elsa.Activities.Design.Api.Models.RecommendedActivityDefinitionPageView",
        ["Definitions.ListDrafts"] = "Elsa.Activities.Design.Api.Models.ActivityManagementPageView`1",
        ["Definitions.AddDraft"] = "Elsa.Activities.Design.Api.Models.ReusableActivityDraftView",
        ["Definitions.ListVersions"] = "Elsa.Activities.Design.Api.Models.ActivityManagementPageView`1",
        ["Drafts.Get"] = "Elsa.Activities.Design.Api.Models.ReusableActivityDraftView",
        ["Drafts.Replace"] = "Elsa.Activities.Design.Api.Models.ReusableActivityDraftView",
        ["Drafts.UpdatePresentation"] = "Elsa.Activities.Design.Api.Models.ReusableActivityDraftView",
        ["Drafts.ConflictCopy"] = "Elsa.Activities.Design.Api.Models.ReusableActivityDraftView",
        ["Drafts.Validate"] = "Elsa.Activities.Design.Api.Models.ActivityDraftValidationView",
        ["Drafts.MigrateProvider"] = "Elsa.Activities.Design.Api.Models.ReusableActivityDraftView",
        ["Drafts.ProposeContract"] = "Elsa.Activities.Design.Api.Models.ActivityContractProposalView",
        ["Drafts.ApplyContractProposal"] = "Elsa.Activities.Design.Api.Models.ReusableActivityDraftView",
        ["Drafts.Discard"] = "System.Void",
        ["Drafts.Diff"] = "Elsa.Activities.Design.Api.Models.ActivityVersionDiffView",
        ["Forks.Apply"] = "Elsa.Activities.Design.Api.Models.ActivityForkReceiptView",
        ["Forks.GetStatus"] = "Elsa.Activities.Design.Api.Models.ActivityForkReceiptView",
        ["Versions.Dependencies"] = "Elsa.Activities.Design.Api.Models.ActivityDependencyPageView",
        ["Versions.Diff"] = "Elsa.Activities.Design.Api.Models.ActivityVersionDiffView",
        ["Versions.Export"] = "System.Text.Json.JsonElement",
        ["Versions.Get"] = "Elsa.Activities.Design.Api.Models.ReusableActivityVersionView",
        ["Versions.Retire"] = "Elsa.Activities.Design.Api.Models.ReusableActivityVersionLifecycleView",
        ["Versions.Restore"] = "Elsa.Activities.Design.Api.Models.ReusableActivityVersionLifecycleView",
        ["Versions.Revoke"] = "Elsa.Activities.Design.Api.Models.ReusableActivityVersionLifecycleView",
        ["UpgradePlans.Create"] = "Elsa.Activities.Design.Api.Models.ActivityUpgradePlanView",
        ["UpgradePlans.Get"] = "Elsa.Activities.Design.Api.Models.ActivityUpgradePlanView",
        ["UpgradePlans.Apply"] = "Elsa.Activities.Design.Api.Models.ActivityUpgradeApplyResultView",
        ["UpgradePlans.GetReceipt"] = "Elsa.Activities.Design.Api.Models.ActivityUpgradeApplyReceiptView",
        ["UpgradePlans.Refresh"] = "Elsa.Activities.Design.Api.Models.ActivityUpgradePlanView"
    };

    [Fact]
    public async Task Real_host_retains_the_38_reviewed_operations_and_additive_data_context_candidate_validation_archive_and_restore()
    {
        await using var host = await ActivitiesDesignMinimalApiHost.StartAsync();
        var endpoints = OwnedEndpoints(host).ToArray();

        Assert.Equal(44, endpoints.Length);
        Assert.Equal(44, endpoints.Select(endpoint => Identity(endpoint)).Distinct().Count());
        Assert.Equal(
            ActivitiesDesignCompatibilityCases.Manifest.Select(route => route.Endpoint)
                .Append(new EndpointIdentity("/design/activities/drafts/{draftId}/activity-data/context", "POST"))
                .Append(new EndpointIdentity("/design/activities/drafts/{draftId}/candidate-validation", "POST"))
                .Append(new EndpointIdentity("/design/activities/versions/{versionId}/candidate-validation", "POST"))
                .Append(new EndpointIdentity("/design/activities/definitions/{definitionId}", "DELETE"))
                .Append(new EndpointIdentity("/design/activities/definitions/{definitionId}/restore", "POST")).OrderBy(endpoint => endpoint.ToString()),
            endpoints.Select(Identity).OrderBy(endpoint => endpoint.ToString()));
    }

    [Fact]
    public async Task Definition_archive_has_manage_metadata_and_no_request_body()
    {
        await using var host = await ActivitiesDesignMinimalApiHost.StartAsync();
        var endpoint = Assert.Single(OwnedEndpoints(host), candidate => Identity(candidate) ==
            new EndpointIdentity("/design/activities/definitions/{definitionId}", "DELETE"));

        Assert.Equal(OperationPrefix + "DefinitionsArchive", endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName);
        Assert.Equal(OwnerId, endpoint.Metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId);
        Assert.Equal([OwnerId], endpoint.Metadata.GetMetadata<ITagsMetadata>()?.Tags);
        Assert.Null(endpoint.Metadata.GetMetadata<IAcceptsMetadata>());
        var disposition = Assert.IsType<EndpointSecurityDispositionMetadata>(endpoint.Metadata.GetMetadata<EndpointSecurityDispositionMetadata>());
        var policy = new PermissionPolicyCodec().Parse(disposition.Value!);
        Assert.Equal([PermissionKey.Normalize("activities/design:manage")], policy.Descriptor!.Permissions);
        var produced = endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>();
        Assert.Contains(produced, metadata => metadata.StatusCode == StatusCodes.Status204NoContent);
        Assert.Contains(produced, metadata => metadata.StatusCode == StatusCodes.Status401Unauthorized);
        Assert.Contains(produced, metadata => metadata.StatusCode == StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task Definition_restore_has_manage_metadata_and_no_request_body()
    {
        await using var host = await ActivitiesDesignMinimalApiHost.StartAsync();
        var endpoint = Assert.Single(OwnedEndpoints(host), candidate => Identity(candidate) ==
            new EndpointIdentity("/design/activities/definitions/{definitionId}/restore", "POST"));

        Assert.Equal(OperationPrefix + "DefinitionsRestore", endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName);
        Assert.Equal(OwnerId, endpoint.Metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId);
        Assert.Equal([OwnerId], endpoint.Metadata.GetMetadata<ITagsMetadata>()?.Tags);
        Assert.Null(endpoint.Metadata.GetMetadata<IAcceptsMetadata>());
        var disposition = Assert.IsType<EndpointSecurityDispositionMetadata>(endpoint.Metadata.GetMetadata<EndpointSecurityDispositionMetadata>());
        var policy = new PermissionPolicyCodec().Parse(disposition.Value!);
        Assert.Equal([PermissionKey.Normalize("activities/design:manage")], policy.Descriptor!.Permissions);
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), metadata => metadata.StatusCode == StatusCodes.Status204NoContent);
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), metadata => metadata.StatusCode == StatusCodes.Status401Unauthorized);
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), metadata => metadata.StatusCode == StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task Version_candidate_validation_has_manage_metadata_and_a_json_request_contract()
    {
        await using var host = await ActivitiesDesignMinimalApiHost.StartAsync();
        var endpoint = Assert.Single(OwnedEndpoints(host), candidate => Identity(candidate) ==
            new EndpointIdentity("/design/activities/versions/{versionId}/candidate-validation", "POST"));

        Assert.Equal(OperationPrefix + "VersionsValidateCandidate", endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName);
        Assert.Equal(OwnerId, endpoint.Metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId);
        Assert.Equal([OwnerId], endpoint.Metadata.GetMetadata<ITagsMetadata>()?.Tags);
        var accepts = Assert.IsAssignableFrom<IAcceptsMetadata>(endpoint.Metadata.GetMetadata<IAcceptsMetadata>());
        Assert.Equal("Elsa.Activities.Design.Api.Commands.ValidateReusableActivityVersionCandidate", accepts.RequestType?.FullName);
        Assert.Contains("application/json", accepts.ContentTypes);
        var disposition = Assert.IsType<EndpointSecurityDispositionMetadata>(endpoint.Metadata.GetMetadata<EndpointSecurityDispositionMetadata>());
        var policy = new PermissionPolicyCodec().Parse(disposition.Value!);
        Assert.Equal([PermissionKey.Normalize("activities/design:manage")], policy.Descriptor!.Permissions);
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), metadata =>
            metadata.StatusCode == StatusCodes.Status200OK && metadata.Type?.FullName == "Elsa.Activities.Design.Api.Models.ActivityCandidateValidationView");
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), metadata => metadata.StatusCode == StatusCodes.Status401Unauthorized);
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), metadata => metadata.StatusCode == StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task Data_context_publishes_its_independent_read_gate_and_owner_wire_contract()
    {
        await using var host = await ActivitiesDesignMinimalApiHost.StartAsync();
        var endpoint = Assert.Single(OwnedEndpoints(host), candidate => Identity(candidate) ==
            new EndpointIdentity("/design/activities/drafts/{draftId}/activity-data/context", "POST"));
        var disposition = Assert.IsType<EndpointSecurityDispositionMetadata>(endpoint.Metadata.GetMetadata<EndpointSecurityDispositionMetadata>());
        var policy = new PermissionPolicyCodec().Parse(disposition.Value!);
        Assert.Equal([PermissionKey.Normalize("activities/design:read")], policy.Descriptor!.Permissions);
        Assert.Equal("Elsa.Activities.Design.Api.Models.ActivityDataSelectionContextRequest", endpoint.Metadata.GetMetadata<IAcceptsMetadata>()!.RequestType!.FullName);
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), x =>
            x.StatusCode == 200 && x.Type?.FullName == "Elsa.Activities.Design.Api.Models.ActivityDataSelectionContextResponse");
    }

    [Fact]
    public async Task Every_operation_publishes_stable_name_tag_owner_authoring_security_accepts_and_produces_metadata()
    {
        await using var host = await ActivitiesDesignMinimalApiHost.StartAsync();

        foreach (var route in ActivitiesDesignCompatibilityCases.Manifest)
        {
            var endpoint = Assert.Single(OwnedEndpoints(host), candidate => Identity(candidate) == route.Endpoint);
            var name = endpoint.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName;
            Assert.Equal(OperationPrefix + Compact(route.Id), name);
            Assert.Equal(OwnerId, endpoint.Metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId);
            Assert.Equal(EndpointAuthoringModels.MinimalApi, endpoint.Metadata.GetMetadata<EndpointAuthoringMetadata>()?.Model);
            Assert.Equal([OwnerId], endpoint.Metadata.GetMetadata<ITagsMetadata>()?.Tags);
            Assert.NotNull(endpoint.Metadata.GetMetadata<AuthorizeAttribute>());

            var disposition = Assert.IsType<EndpointSecurityDispositionMetadata>(endpoint.Metadata.GetMetadata<EndpointSecurityDispositionMetadata>());
            var policy = Assert.IsType<PermissionPolicyParseResult>(new PermissionPolicyCodec().Parse(disposition.Value!));
            Assert.Single(policy.Descriptor!.Permissions);
            Assert.DoesNotContain(PermissionKey.Normalize(PermissionKey.Wildcard), policy.Descriptor.Permissions);
            Assert.Equal(PermissionKey.Normalize(route.Action == "manage" ? "activities/design:manage" : "activities/design:read"), policy.Descriptor.Permissions.Single());

            var accepts = endpoint.Metadata.GetMetadata<IAcceptsMetadata>();
            var expectedRequest = RequestTypes[route.Id];
            if (expectedRequest is null)
                Assert.Null(accepts);
            else
            {
                Assert.NotNull(accepts);
                Assert.Equal(expectedRequest, accepts!.RequestType?.FullName);
                Assert.Contains("application/json", accepts.ContentTypes);
            }

            var produced = endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>();
            Assert.Contains(produced, metadata => metadata.StatusCode == route.SuccessStatus);
            Assert.Contains(produced, metadata => metadata.StatusCode == StatusCodes.Status401Unauthorized);
            Assert.Contains(produced, metadata => metadata.StatusCode == StatusCodes.Status403Forbidden);
            var success = produced.Single(metadata => metadata.StatusCode == route.SuccessStatus);
            Assert.Equal(ResponseTypes[route.Id], TypeKey(success.Type));
        }
    }

    private static IEnumerable<RouteEndpoint> OwnedEndpoints(ActivitiesDesignMinimalApiHost host) =>
        host.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.TrimStart('/').StartsWith("design/activities", StringComparison.OrdinalIgnoreCase) == true);

    private static EndpointIdentity Identity(RouteEndpoint endpoint) => new(
        "/" + endpoint.RoutePattern.RawText!.TrimStart('/'),
        endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Single());

    private static string Compact(string id) => string.Concat(id.Split('.').Select(segment => segment));

    private static string TypeKey(Type? type) => type?.IsGenericType == true
        ? type.GetGenericTypeDefinition().FullName!
        : type?.FullName ?? typeof(void).FullName!;

}
