using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Design.Api.Authorization;
using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Composition;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Workflows.Design.Api.Endpoints.Authoring.InspectActivity;

[Post("activities/inspect")]
[RequirePermission(WorkflowDesignPermissions.Read)]
internal sealed class Endpoint(IActivityStructureService structures, IActivityComposition? composition = null)
    : ApiEndpointWithResult<InspectActivityRequest, InspectActivityResponse>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "AuthoringInspectActivity";
        options.Accepts = ["application/json"];
    }

    public override async Task<EndpointResult<InspectActivityResponse>> HandleAsync(
        InspectActivityRequest request, CancellationToken cancellationToken)
    {
        HttpContext.Response.Headers.CacheControl = "no-store";
        if (composition == null)
            return EndpointResult.Status(StatusCodes.Status501NotImplemented, new InspectActivityResponse([]));
        if (request.Activity is not { } activity || string.IsNullOrWhiteSpace(activity.NodeId))
            throw new ArgumentException("Select an activity to inspect.");
        if (ActivityArgumentLists.Refusals(activity, structures) is [var malformed, ..])
            throw new ArgumentException(ActivityArgumentLists.Describe(malformed));

        var report = await composition.InspectAsync(activity, cancellationToken);
        return EndpointResult.Status(StatusCodes.Status200OK, InspectActivityResponse.From(report, composition.Definitions));
    }
}
