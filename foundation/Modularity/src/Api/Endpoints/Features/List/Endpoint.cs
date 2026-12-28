using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Modularity.Api.Authorization;
using Elsa.Modularity.Api.Constants;
using Elsa.Modularity.Core.Contracts;
using Elsa.Modularity.Core.Models;
using MinimalEndpoints;

namespace Elsa.Modularity.Api.Endpoints.Features.List;

[Get(RouteConstants.DomainPrefix)]
[RequirePermission(ModuleManagementPermissionKeys.Read)]
internal sealed class Endpoint(IFeatureManagementService service) : ApiEndpointWithoutRequest<FeatureCatalogResponse>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "List";

    public override Task<FeatureCatalogResponse> HandleAsync(CancellationToken cancellationToken) =>
        service.GetCatalogAsync(cancellationToken);
}
