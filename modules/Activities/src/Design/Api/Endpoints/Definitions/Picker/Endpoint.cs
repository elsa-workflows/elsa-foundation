using Elsa.Activities.Design.Api.Authorization;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Api.Services;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Activities.Design.Api.Endpoints.Definitions.Picker;

[Get("/design/activities/definitions/picker")]
[RequirePermission(ActivityDesignPermissions.Read)]
[AuthoringProblems]
internal sealed class Endpoint(IRecommendedActivityDefinitionReader service) : ApiEndpoint<ListRecommendedActivityDefinitions, RecommendedActivityDefinitionPageView>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "DefinitionsPicker";
        options.Accepts = ["*/*", "application/json"];
        options.StrictTypedParsing = true;
    }

    public override Task<RecommendedActivityDefinitionPageView> HandleAsync(ListRecommendedActivityDefinitions request, CancellationToken cancellationToken) =>
        service.ListAsync(request, cancellationToken);
}
