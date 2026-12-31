using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Publishing;

[Post("/decisions/{id}/publish")]
[RequirePermission(DecisionPermissions.Publish)]
internal sealed class PublishDecisionEndpoint : DecisionJsonEndpoint<DecisionVersionView>
{
    protected override string Operation => "DecisionsPublish";

    protected override async Task<DecisionVersionView> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var request = await ReadBodyAsync<PublishDecisionRequest>(cancellationToken);
        return await service.PublishAsync(caller, decisionId, request, cancellationToken);
    }
}
