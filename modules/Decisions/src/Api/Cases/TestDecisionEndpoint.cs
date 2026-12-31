using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Decisions.Persistence.Core;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Cases;

[Post("/decisions/{id}/test")]
[RequirePermission(DecisionPermissions.Test)]
internal sealed class TestDecisionEndpoint : DecisionJsonEndpoint<DecisionTestReceipt>
{
    protected override string Operation => "DecisionTest";

    protected override async Task<DecisionTestReceipt> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var decisionId = DecisionId;
        var request = await ReadBodyAsync<TestDecisionRequest>(cancellationToken);
        return await service.TestAsync(caller, decisionId, request, cancellationToken);
    }
}
