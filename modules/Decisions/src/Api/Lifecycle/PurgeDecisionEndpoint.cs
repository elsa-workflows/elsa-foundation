using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Lifecycle;

[Post("/decisions/{id}/purge")]
[RequirePermission(DecisionPermissions.Manage)]
internal sealed class PurgeDecisionEndpoint : DecisionJsonEndpoint<DecisionWriteConfirmation>
{
    protected override string Operation => "DecisionsPurge";

    protected override async Task<DecisionWriteConfirmation> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var request = await ReadBodyAsync<DecisionLifecycleRequest>(cancellationToken);
        return await service.PurgeAsync(caller, decisionId, request, cancellationToken);
    }
}
