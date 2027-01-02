using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Cases;

[Put("/decisions/{id}/cases/{caseId}")]
[RequirePermission(DecisionPermissions.Test)]
internal sealed class UpdateDecisionCaseEndpoint : DecisionJsonEndpoint<DecisionCaseView>
{
    protected override string Operation => "DecisionCaseUpdate";

    protected override async Task<DecisionCaseView> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var caseId = Route("caseId");
        var request = await ReadBodyAsync<SaveDecisionCaseRequest>(cancellationToken);
        return await service.SaveCaseAsync(caller, decisionId, caseId, request, cancellationToken);
    }
}
