using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Design.Api.Authorization;
using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Api.Projections;
using Elsa.Workflows.Design.Api.Services;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Services;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Validations.Core;
using MinimalEndpoints;
using System.Text.Json;

namespace Elsa.Workflows.Design.Api.Endpoints.Definitions.SoftDelete;

[Delete("definitions/{definitionId}")]
[RequirePermission(WorkflowDesignPermissions.Manage)]
internal sealed class Endpoint(
    IWorkflowDefinitionStore definitionStore,
    ISaveWorkflowDefinitionCommand saveCommand,
    WorkflowDefinitionDeletion deletion,
    TimeProvider timeProvider) : ApiEndpoint<SoftDeleteDefinition>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "DefinitionsDelete";
        options.Accepts = ["*/*", "application/json"];
    }

    public override async Task HandleAsync(SoftDeleteDefinition command, CancellationToken cancellationToken)
    {
        var definition = await definitionStore.GetAsync(command.DefinitionId, cancellationToken);
        await deletion.DeleteAsync(HttpContext, [definition.Id], async () =>
        {
            if (definition.DeletedAt is not null)
                return;
            definition.DeletedAt = timeProvider.GetUtcNow();
            definition.DeletedReason = command.Reason;
            await saveCommand.Execute(
                DesignOperationKey.CreateOrGenerate(command.OperationKey),
                definition,
                cancellationToken);
        }, cancellationToken);
    }
}
