using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.History;

[Delete("/decisions/{id}/runs/{runId}")]
[RequirePermission(DecisionPermissions.History)]
internal sealed class DeleteDecisionRunEndpoint : DecisionEndpoint
{
    protected override string Operation => "DecisionRunDelete";

    protected override Task WriteResponseAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken) =>
        service.DeleteRunAsync(caller, new DecisionTestRunReference(DecisionId, Route("runId")), Query("operationId"), cancellationToken);
}
