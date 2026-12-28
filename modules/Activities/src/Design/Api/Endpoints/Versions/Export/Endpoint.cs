using System.Text.Json;
using Elsa.Activities.Design.Api.Authorization;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Api.Services;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.Activities.Design.Api.Endpoints.Versions.Export;

[Get("/design/activities/versions/{versionId}/export")]
[RequirePermission(ActivityDesignPermissions.Read)]
[AuthoringProblems]
internal sealed class Endpoint(ActivityCatalogExporter exporter) : ApiEndpoint<ExportReusableActivityVersion, JsonElement>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "VersionsExport";
        options.Accepts = ["*/*", "application/json"];
    }

    public override Task<JsonElement> HandleAsync(ExportReusableActivityVersion request, CancellationToken cancellationToken) =>
        exporter.ExportAsync(request, cancellationToken);
}
