using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Lifecycle;

[Get("/decisions/recycle-bin")]
[RequirePermission(DecisionPermissions.Read)]
internal sealed class ListRecycledDecisionsEndpoint : DecisionJsonEndpoint<DecisionAssetsResponse>
{
    protected override string Operation => "DecisionsRecycleBin";

    protected override async Task<DecisionAssetsResponse> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken) =>
        new(await service.RecycleBinAsync(caller, cancellationToken));
}
