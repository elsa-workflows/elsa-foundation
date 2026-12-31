using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.History;

[Get("/decisions/{id}/runs/{runId}")]
[RequirePermission(DecisionPermissions.History)]
internal sealed class GetDecisionRunEndpoint : DecisionJsonEndpoint<DecisionTestReceipt>
{
    protected override string Operation => "DecisionRun";

    protected override Task<DecisionTestReceipt> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken) =>
        service.GetRunAsync(caller, new DecisionTestRunReference(DecisionId, Route("runId")), cancellationToken);
}
