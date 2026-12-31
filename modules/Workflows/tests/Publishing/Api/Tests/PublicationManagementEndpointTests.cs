using Elsa.Workflows.Publishing.Api.Authorization;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Workflows.Publishing.Api.Capabilities;
using Elsa.Workflows.Publishing.Api.Models;
using Elsa.Workflows.Publishing.Api.Requests;
using Elsa.Workflows.Publishing.Api.Tests.Support;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Core.Requests;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed class PublicationManagementEndpointTests
{
    public static TheoryData<string, string, string> ManagementEndpoints => new()
    {
        { "PreflightWorkflowPublicationSnapshotEndpoint", "publishing/workflows/preflight", WorkflowPublishingPermissions.Read },
        { "PreflightWorkflowPublicationEndpoint", "publishing/workflows/{versionId:regex(^(?!drafts$).+$)}/preflight", WorkflowPublishingPermissions.Read },
        { "PublishWorkflowEndpoint", "publishing/workflows/{versionId:regex(^(?!drafts$).+$)}/publish", WorkflowPublishingPermissions.Manage },
        { "UnpublishPublicationSlotEndpoint", "publishing/workflows/{definitionId}/slots/{slotName}", WorkflowPublishingPermissions.Manage },
        { "UnpublishPublicationSlotAtRevisionEndpoint", "publishing/workflows/{definitionId}/slots/{slotName}/unpublish/{expectedRevision}", WorkflowPublishingPermissions.Manage },
        { "RestorePublicationSlotEndpoint", "publishing/workflows/{definitionId}/slots/{slotName}/restore", WorkflowPublishingPermissions.Manage },
        { "GetPublicationRecordEndpoint", "publishing/publications/{publicationId}", WorkflowPublishingPermissions.Read },
        { "GetWorkflowPublicationPolicyEndpoint", "publishing/workflows/{definitionId}/policy", WorkflowPublishingPermissions.Read },
        { "SetWorkflowPublicationPolicyEndpoint", "publishing/workflows/{definitionId}/policy", WorkflowPublishingPermissions.Manage }
    };

    [Theory]
    [MemberData(nameof(ManagementEndpoints))]
    public void Canonical_endpoint_has_pinned_route_and_action_scoped_permission(
        string endpointName,
        string route,
        string permission)
    {
        var endpoint = PublishingMinimalApiTestSurface.Named(endpointName);

        Assert.Equal(route, endpoint.RoutePattern.RawText?.TrimStart('/'));
        var authorization = Assert.Single(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
        var parsed = new PermissionPolicyCodec().Parse(authorization.Policy!);
        Assert.Equal(PermissionPolicyParseStatus.Valid, parsed.Status);
        var descriptor = Assert.IsType<PermissionPolicyDescriptor>(parsed.Descriptor);
        Assert.Equal(PermissionRequirementMode.Single, descriptor.Mode);
        Assert.Equal(PermissionKey.Normalize(permission), Assert.Single(descriptor.Permissions));
    }

    // #1637: #1498 removed the publication-slots relation along with the slot GETs it used to derive URLs
    // for, but never replaced it for the two lifecycle commands Publishing kept. A capability-driven client
    // that never hardcodes routes could no longer discover unpublish or restore.
    public static TheoryData<string, string, string, string> SlotLifecycleRelations => new()
    {
        { "publication-slot-unpublish", "UnpublishPublicationSlotEndpoint", "publishing/workflows/{definitionId}/slots/{slotName}", "DELETE" },
        { "publication-slot-unpublish-reviewed", "UnpublishPublicationSlotAtRevisionEndpoint", "publishing/workflows/{definitionId}/slots/{slotName}/unpublish/{expectedRevision}", "POST" },
        { "publication-slot-restore", "RestorePublicationSlotEndpoint", "publishing/workflows/{definitionId}/slots/{slotName}/restore", "POST" }
    };

    [Theory]
    [MemberData(nameof(SlotLifecycleRelations))]
    public void The_slot_lifecycle_relations_mirror_their_mapped_routes_without_moving_the_contract_major(
        string rel,
        string endpointName,
        string expectedHref,
        string expectedMethod)
    {
        var link = Assert.Single(PublishingApiCapabilities.BaseDeclaration.Links, candidate => candidate.Rel == rel);
        var endpoint = PublishingMinimalApiTestSurface.Named(endpointName);
        var route = endpoint.RoutePattern.RawText!.TrimStart('/');

        // A typo in either of the two strings a client is pinned to would otherwise ship silently.
        Assert.True(link.Templated);
        Assert.Equal(expectedHref, link.Href);
        Assert.Equal(link.Href, route);
        Assert.False(link.Href.StartsWith('/'));
        Assert.Equal(expectedMethod, Assert.Single(endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods));
        // The relation is additive, so clients that pin the major keep working.
        Assert.Equal(1, PublishingApiCapabilities.BaseDeclaration.ContractMajorVersion);
    }

    [Fact]
    public void Publication_actions_have_stable_names_on_the_wire()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));

        Assert.Equal("""["replace","sideBySide"]""", JsonSerializer.Serialize(Enum.GetValues<PublicationActionView>(), options));
        Assert.Equal("""["replace","requireExplicitSlot"]""", JsonSerializer.Serialize(Enum.GetValues<PublicationPolicyDefaultActionView>(), options));
    }

    [Fact]
    public void Internal_publication_statuses_map_to_the_stable_management_contract()
    {
        var expected = new Dictionary<PublicationStatus, PublicationStatusView>
        {
            [PublicationStatus.Candidate] = PublicationStatusView.Preparing,
            [PublicationStatus.PendingProjection] = PublicationStatusView.Pending,
            [PublicationStatus.Active] = PublicationStatusView.Active,
            [PublicationStatus.Retired] = PublicationStatusView.Retired,
            [PublicationStatus.Failed] = PublicationStatusView.Failed
        };

        Assert.All(expected, pair => Assert.Equal(pair.Value, PublicationContract.ToView(pair.Key)));
    }

    [Fact]
    public void Trigger_preflight_maps_internal_claims_to_the_stable_client_shape()
    {
        var claim = new Elsa.Workflows.Publishing.Core.Models.PublicationTriggerClaim(
            "claim-1", "publication-1", "artifact-1", "node-1", "Http", "/bar",
            Elsa.Workflows.Publishing.Core.Models.PublicationTriggerCardinality.Exclusive,
            new Dictionary<string, string>());
        var change = PublicationTriggerChangeView.From(new Elsa.Workflows.Publishing.Core.Models.PublicationTriggerChange(
            "Http", "/bar", Elsa.Workflows.Publishing.Core.Models.PublicationTriggerChangeKind.Added, claim));

        Assert.Equal("http:/bar", change.Key);
        Assert.Equal(PublicationTriggerChangeKindView.Added, change.Change);
        Assert.Equal(PublicationTriggerCardinalityView.Exclusive, change.Cardinality);
    }

    [Fact]
    public void Trigger_conflict_view_adds_a_descriptor_without_changing_its_stable_key()
    {
        var conflict = new PublicationTriggerConflict(
            "publication-1",
            "blue",
            "Http",
            "get:/orders",
            PublicationTriggerCardinality.Exclusive,
            "claim-1")
        {
            Descriptor = "GET /orders"
        };

        var view = PublicationTriggerConflictView.From(conflict);
        var json = JsonSerializer.Serialize(view, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal("http:get:/orders", view.Key);
        Assert.Equal("GET /orders", view.Descriptor);
        Assert.Contains("\"key\":\"http:get:/orders\"", json, StringComparison.Ordinal);
        Assert.Contains("\"descriptor\":\"GET /orders\"", json, StringComparison.Ordinal);
    }
}
