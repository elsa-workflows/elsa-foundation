using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Design.Api.Authorization;
using Elsa.Workflows.Design.Core.Composition;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Workflows.Design.Api.ActivityComposition.Endpoints.EvaluatePlacement;

internal sealed record Request(IReadOnlyList<PlacementScope> Path, IReadOnlyList<ActivityNode> Candidates);

[Post("activities/placement")]
[RequirePermission(WorkflowDesignPermissions.Read)]
internal sealed class Endpoint(IActivityStructureService structures, IActivityPlacement? placement = null)
    : ApiEndpointWithResult<Request, PlacementReport>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "AuthoringEvaluatePlacement";
        options.Accepts = ["application/json"];
    }

    public override async Task<EndpointResult<PlacementReport>> HandleAsync(Request request, CancellationToken cancellationToken)
    {
        HttpContext.Response.Headers.CacheControl = "no-store";
        if (placement == null)
            return EndpointResult.Status(StatusCodes.Status501NotImplemented, new PlacementReport([], [], []));
        if (request.Path is not { Count: <= 64 } || request.Candidates is not { Count: > 0 and <= 256 } ||
            request.Path.Any(s => s?.Owner == null || string.IsNullOrWhiteSpace(s.Property)))
            throw new ArgumentException("Supply an activity path and up to 256 candidates.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var activity in request.Candidates)
        {
            if (activity == null || string.IsNullOrWhiteSpace(activity.NodeId) || !ids.Add(activity.NodeId))
                throw new ArgumentException("Supply unique candidate IDs.");
            if (ActivityArgumentLists.Refusals(activity, structures) is [var malformed, ..])
                throw new ArgumentException(ActivityArgumentLists.Describe(malformed));
        }
        foreach (var scope in request.Path)
            if (ActivityArgumentLists.Refusals(scope.Owner).FirstOrDefault() is { } error)
                throw new ArgumentException(ActivityArgumentLists.Describe(error));
        return EndpointResult.Status(StatusCodes.Status200OK,
            await placement.EvaluateAsync(request.Path, request.Candidates, cancellationToken));
    }
}
