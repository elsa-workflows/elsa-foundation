using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Authoring;

[Post("/decisions/{id}/validate")]
[RequirePermission(DecisionPermissions.Manage)]
internal sealed class ValidateDecisionEndpoint : DecisionJsonEndpoint<DecisionValidation>
{
    protected override string Operation => "DecisionsValidate";

    protected override async Task<DecisionValidation> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var request = await ReadBodyAsync<ValidateDecisionRequest>(cancellationToken);
        return await service.ValidateAsync(caller, decisionId, request, cancellationToken);
    }
}
