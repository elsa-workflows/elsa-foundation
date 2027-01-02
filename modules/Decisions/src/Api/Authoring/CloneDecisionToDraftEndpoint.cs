using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Authoring;

[Post("/decisions/{id}/clone-to-draft")]
[RequirePermission(DecisionPermissions.Manage)]
internal sealed class CloneDecisionToDraftEndpoint : DecisionJsonEndpoint<DecisionAssetView>
{
    protected override string Operation => "DecisionsClone";

    protected override async Task<DecisionAssetView> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var request = await ReadBodyAsync<CloneDecisionRequest>(cancellationToken);
        return await service.CloneAsync(caller, decisionId, request, cancellationToken);
    }
}
