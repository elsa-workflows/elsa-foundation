using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Publishing;

[Post("/decisions/{id}/unpublish")]
[RequirePermission(DecisionPermissions.Publish)]
internal sealed class UnpublishDecisionEndpoint : DecisionJsonEndpoint<DecisionWriteConfirmation>
{
    protected override string Operation => "DecisionsUnpublish";

    protected override async Task<DecisionWriteConfirmation> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var request = await ReadBodyAsync<DecisionLifecycleRequest>(cancellationToken);
        return await service.UnpublishAsync(caller, decisionId, request, cancellationToken);
    }
}
