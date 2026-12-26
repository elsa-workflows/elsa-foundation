using Elsa.Workflows.Design.Api.Services;
using Elsa.Workflows.Design.Core.Contracts;

namespace Elsa.Workflows.Design.Api.Endpoints.Versions;

/// <summary>The check of the endpoints that change a workflow's versions, once the version names its definition.</summary>
internal static class WorkflowVersionManagement
{
    public static async Task RequireAsync(IEnumerable<IWorkflowDefinitionAuthorizer> authorizers, string definitionId, CancellationToken cancellationToken)
    {
        if (authorizers.ToArray() is not [var authorizer] || !await authorizer.CanManageAsync(definitionId, cancellationToken))
            throw new WorkflowLibraryAuthorizationException("You are not allowed to change the versions of this workflow.");
    }
}
