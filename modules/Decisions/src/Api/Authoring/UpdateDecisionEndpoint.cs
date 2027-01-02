using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Authoring;

[Put("/decisions/{id}")]
[RequirePermission(DecisionPermissions.Manage)]
internal sealed class UpdateDecisionEndpoint : DecisionJsonEndpoint<DecisionAssetView>
{
    protected override string Operation => "DecisionsUpdate";

    protected override async Task<DecisionAssetView> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var request = await ReadBodyAsync<SaveDecisionRequest>(cancellationToken);
        return await service.SaveAsync(caller, decisionId, request, cancellationToken);
    }
}
