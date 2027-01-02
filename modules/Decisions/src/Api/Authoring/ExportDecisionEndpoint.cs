using Elsa.Decisions.Core;
using Elsa.Decisions.Design;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.Decisions.Api.Authoring;

[Get("/decisions/{id}/export")]
[RequirePermission(DecisionPermissions.Source)]
internal sealed class ExportDecisionEndpoint : DecisionEndpoint
{
    protected override string Operation => "DecisionsExport";
    protected override Type ResponseType => typeof(string);
    protected override string ContentType => "application/xml";

    protected override async Task WriteResponseAsync(
        IDecisionAdministration service, DecisionCaller caller, CancellationToken cancellationToken)
    {
        var xml = await service.ExportAsync(caller, DecisionId, HttpContext.Request.Query["versionId"].FirstOrDefault(), cancellationToken);
        HttpContext.Response.ContentType = "application/xml; charset=utf-8";
        HttpContext.Response.Headers.ContentDisposition = "attachment; filename=decision.dmn";
        await HttpContext.Response.WriteAsync(xml, cancellationToken);
    }
}
