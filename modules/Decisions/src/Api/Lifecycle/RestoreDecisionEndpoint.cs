using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Lifecycle;

[Post("/decisions/{id}/restore")]
[RequirePermission(DecisionPermissions.Manage)]
internal sealed class RestoreDecisionEndpoint : DecisionJsonEndpoint<DecisionWriteConfirmation>
{
    protected override string Operation => "DecisionsRestore";

    protected override async Task<DecisionWriteConfirmation> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var request = await ReadBodyAsync<DecisionLifecycleRequest>(cancellationToken);
        return await service.RestoreAsync(caller, decisionId, request, cancellationToken);
    }
}
