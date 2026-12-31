using Elsa.Foundation.Identity.Authorization;
using Elsa.PacedCalls.Core;
using MinimalEndpoints;

namespace Elsa.PacedCalls.Api.Gates;

internal sealed record EndpointsResponse(IReadOnlyList<EndpointBacklog> Items);

[Get("/paced-calls/endpoints")]
[RequirePermission(PacedCallsPermissions.Read)]
internal sealed class ListEndpointsEndpoint(IPacedCallBacklog backlog) : ApiEndpointWithoutRequest<EndpointsResponse>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "PacedCallsListEndpoints";

    public override async Task<EndpointsResponse> HandleAsync(CancellationToken cancellationToken) =>
        new(await backlog.GetEndpointsAsync(cancellationToken));
}
