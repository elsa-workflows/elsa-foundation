using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Authoring;

[Post("/decisions")]
[RequirePermission(DecisionPermissions.Manage)]
internal sealed class CreateDecisionEndpoint : DecisionJsonEndpoint<DecisionAssetView>
{
    protected override string Operation => "DecisionsCreate";

    protected override async Task<DecisionAssetView> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var request = await ReadBodyAsync<SaveDecisionRequest>(cancellationToken);
        return await service.SaveAsync(caller, null, request, cancellationToken);
    }
}
