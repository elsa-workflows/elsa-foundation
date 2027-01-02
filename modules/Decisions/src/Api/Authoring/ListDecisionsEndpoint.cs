using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Authoring;

[Get("/decisions")]
[RequirePermission(DecisionPermissions.Read)]
internal sealed class ListDecisionsEndpoint : DecisionJsonEndpoint<DecisionAssetsResponse>
{
    protected override string Operation => "DecisionsList";

    protected override async Task<DecisionAssetsResponse> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken) =>
        new(await service.ListAsync(caller, cancellationToken));
}
