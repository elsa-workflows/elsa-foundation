using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Cases;

[Delete("/decisions/{id}/cases/{caseId}")]
[RequirePermission(DecisionPermissions.Test)]
internal sealed class DeleteDecisionCaseEndpoint : DecisionEndpoint
{
    protected override string Operation => "DecisionCaseDelete";

    protected override Task WriteResponseAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken) =>
        service.DeleteCaseAsync(caller, DecisionId, Route("caseId"), Query("operationId"), Query("expectedRevision"), cancellationToken);
}
