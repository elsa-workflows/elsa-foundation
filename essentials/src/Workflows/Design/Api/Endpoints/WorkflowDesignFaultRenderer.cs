using Elsa.Workflows.Design.Api.Endpoints.Versions.Restore;
using Elsa.Workflows.Design.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MinimalEndpoints;

namespace Elsa.Workflows.Design.Api.Endpoints;

/// <summary>
/// Renders the Design owner's coded failures in the established design error shape with an additive
/// <c>errorCode</c>, ahead of <see cref="WorkflowDesignExceptionTranslator"/>, whose problems carry no code.
/// </summary>
/// <remarks>
/// An owning authorizer that cannot reach a decision raises <see cref="WorkflowDefinitionAuthorizationException"/>.
/// It is answered as unavailable (503 with <see cref="WorkflowDefinitionAuthorizationException.UnavailableCode"/>),
/// fail-closed and distinct from the denied 403, on every Design endpoint whichever authorizer raised it. The body
/// carries only the exception's fixed message; the inner cause is logged and never written.
/// </remarks>
internal sealed class WorkflowDesignFaultRenderer : IEndpointFaultRenderer
{
    public async ValueTask<bool> TryWriteAsync(HttpContext context, Exception exception)
    {
        (int Status, string Code)? fault = exception switch
        {
            WorkflowDefinitionAuthorizationException => (StatusCodes.Status503ServiceUnavailable, WorkflowDefinitionAuthorizationException.UnavailableCode),
            WorkflowVersionInUseException => (StatusCodes.Status409Conflict, "version-in-use"),
            DraftHasChangesException => (StatusCodes.Status409Conflict, "draft-has-changes"),
            _ => null
        };
        if (fault is not { } known)
            return false;

        if (exception is WorkflowDefinitionAuthorizationException unavailable)
            context.RequestServices.GetService<ILoggerFactory>()?
                .CreateLogger(WorkflowsDesignApi.OwnerId)
                .LogWarning(unavailable, "Workflow definition authorization for the {Operation} operation could not be completed.", unavailable.Operation);
        await WorkflowDesignProblemWriter.WriteAsync(context, EndpointProblem.General(known.Status, exception.Message), known.Code);
        return true;
    }
}
