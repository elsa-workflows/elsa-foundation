using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Cases;

[Get("/decisions/{id}/cases")]
[RequirePermission(DecisionPermissions.Test)]
internal sealed class ListDecisionCasesEndpoint : DecisionJsonEndpoint<DecisionCasesResponse>
{
    protected override string Operation => "DecisionCases";

    protected override async Task<DecisionCasesResponse> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken) =>
        new(await service.CasesAsync(caller, DecisionId, cancellationToken));
}
