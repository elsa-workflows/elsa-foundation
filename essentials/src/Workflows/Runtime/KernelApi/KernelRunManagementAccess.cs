using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Microsoft.AspNetCore.Http;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>Projects the existing kernel operator permissions onto run reads for Studio.</summary>
/// <remarks>The general management grant and selected run policy are display hints. The action endpoint also applies its own request checks.</remarks>
internal sealed class KernelRunManagementAccess(IHttpContextAccessor http, NormalizedPrincipalValidator principals,
    IPermissionAuthorizationService authorization, KernelRuns runs)
{
    internal async ValueTask<KernelRunOperatorCaller?> GetCallerAsync(CancellationToken cancellationToken)
    {
        if (http.HttpContext is not { } context ||
            KernelRunOperatorCaller.Read(context.User, principals) is not { } caller || !caller.Matches(runs.Tenant))
            return null;

        return await AuthorizeAsync(caller, resource: null, cancellationToken) ? caller : null;
    }

    internal ValueTask<bool> CanManageAsync(KernelRunOperatorCaller? caller, WorkflowExecutionState state,
        CancellationToken cancellationToken) =>
        caller is null ? ValueTask.FromResult(false) : AuthorizeAsync(caller, state, cancellationToken);

    private async ValueTask<bool> AuthorizeAsync(KernelRunOperatorCaller caller, WorkflowExecutionState? resource,
        CancellationToken cancellationToken)
    {
        var permission = new PermissionEvaluationContext(caller.Principal, WorkflowRuntimePermissions.WorkflowRuntimeManage,
            caller.Tenant, resource);
        return (await authorization.AuthorizeAsync(permission, cancellationToken)).Succeeded;
    }
}
