using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Cases;

[Post("/decisions/{id}/cases")]
[RequirePermission(DecisionPermissions.Test)]
internal sealed class CreateDecisionCaseEndpoint : DecisionJsonEndpoint<DecisionCaseView>
{
    protected override string Operation => "DecisionCaseCreate";

    protected override async Task<DecisionCaseView> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var request = await ReadBodyAsync<SaveDecisionCaseRequest>(cancellationToken);
        return await service.SaveCaseAsync(caller, decisionId, null, request, cancellationToken);
    }
}
