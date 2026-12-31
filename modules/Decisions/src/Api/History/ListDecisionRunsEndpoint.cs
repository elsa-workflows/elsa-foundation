using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.History;

[Get("/decisions/{id}/runs")]
[RequirePermission(DecisionPermissions.History)]
internal sealed class ListDecisionRunsEndpoint : DecisionJsonEndpoint<DecisionRunsResponse>
{
    protected override string Operation => "DecisionRuns";

    protected override async Task<DecisionRunsResponse> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken) =>
        new(await service.RunsAsync(caller, DecisionId, cancellationToken));
}
