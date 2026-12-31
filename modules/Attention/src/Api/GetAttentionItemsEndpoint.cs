using Elsa.Attention.Core;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using MinimalEndpoints;

namespace Elsa.Attention.Api;

[Get("/_elsa/attention/items")]
[RequirePermission(AttentionPermissions.Read)]
internal sealed class GetAttentionItemsEndpoint(IAttentionAggregationService attention) : ApiEndpoint<GetAttentionItemsRequest, AttentionAggregationResult>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "GetAttentionItems";

    public override Task<AttentionAggregationResult> HandleAsync(GetAttentionItemsRequest request, CancellationToken cancellationToken)
    {
        var caller = new AttentionQueryContext(HttpContext.User, HttpContext.User.FindFirst(IdentityClaimTypes.TenantId)?.Value);
        return attention.AggregateAsync(new AttentionQuery(caller, request.ContributorId), cancellationToken);
    }
}
