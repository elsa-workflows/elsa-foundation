using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Workflows.Design.Api.Authorization;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using MinimalEndpoints;

namespace Elsa.Workflows.Design.Api.Endpoints.Versions.Delete;

[Delete("versions/{versionId}")]
[RequirePermission(WorkflowDesignPermissions.Manage)]
public sealed class Endpoint(
    IWorkflowDefinitionVersionStore versionStore,
    IDeleteWorkflowDefinitionVersionCommand deleteCommand,
    IEnumerable<IWorkflowDefinitionAuthorizer> authorizers) : ApiEndpoint<DeleteVersion>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "VersionsDelete";
        options.Accepts = ["*/*", "application/json"];
    }

    public override async Task HandleAsync(DeleteVersion request, CancellationToken cancellationToken)
    {
        var version = await versionStore.GetAsync(request.VersionId, cancellationToken);
        await WorkflowVersionManagement.RequireAsync(authorizers, version.DefinitionId, cancellationToken);
        await deleteCommand.Execute(DesignOperationKey.CreateOrGenerate(request.OperationKey), version.Id, cancellationToken);
    }
}
