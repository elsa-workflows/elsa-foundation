using System.Data.Common;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Api.Capabilities.Models;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Contracts;
using Elsa.Workflows.Runtime.Api.Endpoints;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Runtime.KernelHost;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>Reads and erases one recorded value. The activity execution read lists them.</summary>
internal static class KernelRecordedValueEndpoints
{
    internal const string Route =
        "runtime/workflows/instances/{workflowExecutionId}/activity-executions/{activityExecutionId}/value-evidence/{evidenceId}/payload";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, ReadAsync)
            .WithOwner(WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeRead)
            .WithName("ReadActivityExecutionValue")
            .WithMetadata(new RuntimeProblemShapeMetadata("reading a recorded value", false, false, null))
            .Produces<ActivityExecutionValuePayloadView>();

        endpoints.MapDelete(Route, EraseAsync)
            .WithOwner(WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("EraseActivityExecutionValue")
            .WithMetadata(new RuntimeProblemShapeMetadata("erasing a recorded value", false, false, null))
            .Produces(StatusCodes.Status204NoContent);
    }

    private static Task<IResult> ReadAsync(string workflowExecutionId, string activityExecutionId, string evidenceId, HttpContext context,
        IActivityExecutionValuePayloadReader values, TimeProvider clock) =>
        WithBudgetAsync(context, clock, async token =>
        {
            var read = await values.ReadAsync(workflowExecutionId, activityExecutionId, evidenceId, token);
            switch (read.Outcome)
            {
                case ActivityExecutionValuePayloadReadOutcome.Resolved:
                    return Results.Ok(read.Value);
                case ActivityExecutionValuePayloadReadOutcome.Denied:
                    await ActivityExecutionProblemDetails.ForbiddenAsync(context, token);
                    break;
                case ActivityExecutionValuePayloadReadOutcome.Unavailable:
                    await ActivityExecutionProblemDetails.ValueUnavailableAsync(context, token);
                    break;
                default:
                    await ActivityExecutionProblemDetails.NotFoundAsync(context, token);
                    break;
            }
            return Results.Empty;
        });

    private static Task<IResult> EraseAsync(string workflowExecutionId, string activityExecutionId, string evidenceId, HttpContext context,
        KernelRunReader reader, KernelRuns runs, KernelRecordedValues values, IActivityInspectionContextAsync inspection,
        NormalizedPrincipalValidator principals, [FromServices] IPermissionAuthorizationService authorization, TimeProvider clock) =>
        WithBudgetAsync(context, clock, async token =>
        {
            if (KernelRunOperatorCaller.Read(context.User, principals) is not { } caller || !caller.Matches(runs.Tenant) ||
                await reader.GetAsync(workflowExecutionId, token) is not { } run ||
                !await inspection.CanInspectStructureAsync(run.State, token))
                return Results.NotFound();
            var permission = new PermissionEvaluationContext(caller.Principal, WorkflowRuntimePermissions.WorkflowRuntimeManage, caller.Tenant, run.State);
            return (await authorization.AuthorizeAsync(permission, token)).Succeeded && await values.EraseAsync(run, activityExecutionId, evidenceId, token)
                ? Results.NoContent()
                : Results.NotFound();
        });

    private static async Task<IResult> WithBudgetAsync(HttpContext context, TimeProvider clock, Func<CancellationToken, Task<IResult>> work)
    {
        context.Response.Headers.CacheControl = "no-store";
        using var deadline = new CancellationTokenSource(Budget, clock);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, deadline.Token);
        try { return await work(budget.Token); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested)
        { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
        catch (Exception error) when (error is TimeoutException or DbException { IsTransient: true })
        {
            context.RequestAborted.ThrowIfCancellationRequested();
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }
}
