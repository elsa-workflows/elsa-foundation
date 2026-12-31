using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Publishing;

[Get("/decisions/{id}/versions")]
[RequirePermission(DecisionPermissions.Read)]
internal sealed class ListDecisionVersionsEndpoint : DecisionJsonEndpoint<DecisionVersionsResponse>
{
    protected override string Operation => "DecisionVersions";

    protected override async Task<DecisionVersionsResponse> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken) =>
        new(await service.VersionsAsync(caller, DecisionId, cancellationToken));
}
