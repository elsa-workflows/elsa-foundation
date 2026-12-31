using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Authoring;

[Get("/decisions/{id}")]
[RequirePermission(DecisionPermissions.Read)]
internal sealed class GetDecisionEndpoint : DecisionJsonEndpoint<DecisionAssetView>
{
    protected override string Operation => "DecisionsGet";

    protected override Task<DecisionAssetView> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken) =>
        service.GetAsync(caller, DecisionId, cancellationToken);
}
