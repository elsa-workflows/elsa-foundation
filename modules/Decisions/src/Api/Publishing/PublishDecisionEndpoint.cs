using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Publishing;

[Post("/decisions/{id}/publish")]
[RequirePermission(DecisionPermissions.Publish)]
internal sealed class PublishDecisionEndpoint : ApiEndpoint
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "DecisionsPublish";
        options.ResponseType = typeof(DecisionVersionView);
        options.SuccessStatus = StatusCodes.Status200OK;
        options.ContainFailures = false;
    }

    public override Task HandleAsync(CancellationToken cancellationToken) =>
        DecisionsApi.HandleAsync(HttpContext, async (context, service, caller) =>
        {
            var id = DecisionsApi.Id(context);
            var request = await DecisionsApi.ReadBodyAsync<PublishDecisionRequest>(context);
            return await service.PublishAsync(caller, id, request, cancellationToken);
        });
}
