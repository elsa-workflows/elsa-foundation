using Elsa.Activities.Design.Api.Authorization;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Activities.Design.Api.Endpoints.Drafts.Diff;

[Post("/design/activities/drafts/{draftId}/diff")]
[RequirePermission(ActivityDesignPermissions.Read)]
[AuthoringProblems]
internal sealed class Endpoint(IActivityVersionDiffService service) : ApiEndpoint<PreviewActivityDraftDiff, ActivityVersionDiffView>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "DraftsDiff";
        options.Accepts = ["application/json"];
        options.BodyMode = EndpointBodyMode.RequiredWithContentType;
    }

    public override Task<ActivityVersionDiffView> HandleAsync(PreviewActivityDraftDiff request, CancellationToken cancellationToken) =>
        service.PreviewDraftAsync(request, cancellationToken);
}
