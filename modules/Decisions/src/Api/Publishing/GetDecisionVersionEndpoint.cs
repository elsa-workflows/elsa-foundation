using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Publishing;

[Get("/decisions/{id}/versions/{versionId}")]
[RequirePermission(DecisionPermissions.Read)]
internal sealed class GetDecisionVersionEndpoint : DecisionJsonEndpoint<DecisionVersionView>
{
    protected override string Operation => "DecisionVersion";

    protected override Task<DecisionVersionView> ExecuteAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken) =>
        service.GetVersionAsync(caller, new DecisionVersionReference(DecisionId, Route("versionId")), cancellationToken);
}
