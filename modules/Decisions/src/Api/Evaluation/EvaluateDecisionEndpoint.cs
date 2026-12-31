using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Evaluation;

[Post("/decisions/{id}/evaluate")]
[RequirePermission(DecisionPermissions.Evaluate)]
internal sealed class EvaluateDecisionEndpoint : DecisionJsonEndpoint<DecisionEvaluation>
{
    protected override string Operation => "DecisionsEvaluate";

    protected override async Task<DecisionEvaluation> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var request = await ReadBodyAsync<EvaluateDecisionRequest>(cancellationToken);
        return await service.EvaluateAsync(caller, decisionId, request, cancellationToken);
    }
}
