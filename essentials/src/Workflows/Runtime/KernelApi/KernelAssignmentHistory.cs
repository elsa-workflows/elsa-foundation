using System.Data.Common;
using System.Text.Json;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Api.Capabilities.Models;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Capabilities;
using Elsa.Workflows.Runtime.Api.Endpoints;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Elsa.Workflows.Runtime.KernelApi;

internal static class KernelAssignmentHistory
{
    internal const string Route = "runtime/workflows/instances/{workflowExecutionId}/history/variable-assignments";
    private const string PayloadRoute = Route + "/{revision:long}/{ordinal:int}/payload";
    private const int PageSize = 100;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    internal sealed record Occurrence(long Revision, int Ordinal, string Declaration, string ActivityExecution, DateTimeOffset RecordedAt, string Status);
    internal sealed record Page(IReadOnlyList<Occurrence> Items, long? NextRevision, int? NextOrdinal);
    internal sealed record Payload(string Status, JsonElement? Value);

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, ListAsync)
            .WithOwner(WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeRead)
            .WithName("ListWorkflowRunVariableAssignments")
            .WithMetadata(new RuntimeProblemShapeMetadata("handling workflow assignment history", false, false, null))
            .Produces<Page>();

        endpoints.MapGet(PayloadRoute, ReadAsync)
            .WithOwner(WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeRead)
            .WithName("ReadWorkflowRunVariableAssignmentPayload")
            .WithMetadata(new RuntimeProblemShapeMetadata("handling workflow assignment history", false, false, null))
            .Produces<Payload>();

        endpoints.MapDelete(PayloadRoute, EraseAsync)
            .WithOwner(WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("EraseWorkflowRunVariableAssignmentPayload")
            .WithMetadata(new RuntimeProblemShapeMetadata("handling workflow assignment history", false, false, null))
            .Produces(StatusCodes.Status204NoContent);
    }

    private static Task<IResult> ListAsync(string workflowExecutionId, long? afterRevision, int? afterOrdinal,
        HttpContext context, KernelRunReader reader, KernelRuns runs, IActivityInspectionContextAsync authorization, TimeProvider clock) =>
        WithBudgetAsync(context, clock, async token =>
        {
            if (afterRevision.HasValue != afterOrdinal.HasValue || afterRevision is <= 0 || afterOrdinal is <= 0)
                return Results.BadRequest();
            var run = await ReadAuthorizedRunAsync(workflowExecutionId, reader, authorization, token);
            if (run is null) return Results.NotFound();

            var rows = await runs.ListAssignmentsAsync(run.View.Header.Ref, afterRevision ?? 0, afterOrdinal ?? 0, PageSize + 1, token);
            var results = rows.Take(PageSize).Select(row => new Occurrence(row.Revision, row.Ordinal, row.Declaration,
                row.ActivityExecution, DateTimeOffset.FromUnixTimeMilliseconds(row.RecordedAt), row.Disposition.ToString())).ToArray();
            var last = rows.Count > PageSize ? results[^1] : null;
            return Results.Ok(new Page(results, last?.Revision, last?.Ordinal));
        });

    private static Task<IResult> ReadAsync(string workflowExecutionId, long revision, int ordinal, HttpContext context,
        KernelRunReader reader, KernelRuns runs, IActivityInspectionContextAsync authorization, TimeProvider clock) =>
        WithBudgetAsync(context, clock, async token =>
        {
            if (revision <= 0 || ordinal <= 0) return Results.NotFound();
            var run = await ReadAuthorizedRunAsync(workflowExecutionId, reader, authorization, token);
            if (run is null || string.IsNullOrWhiteSpace(authorization.AuditSubject) ||
                string.IsNullOrWhiteSpace(authorization.RequestCorrelationId) ||
                !await authorization.CanResolveSensitiveValuePayloadsAsync(run.State, token))
                return Results.NotFound();

            var payload = await runs.ReadAssignmentAsync(run.View.Header.Ref, revision, ordinal, authorization.AuditSubject,
                authorization.RequestCorrelationId, token);
            if (payload is null || !await authorization.CanResolveSensitiveValuePayloadsAsync(run.State, token))
                return Results.NotFound();

            return Results.Ok(new Payload(payload.Disposition.ToString(),
                payload.Payload is { } bytes ? JsonSerializer.Deserialize<JsonElement>(bytes) : null));
        });

    private static Task<IResult> EraseAsync(string workflowExecutionId, long revision, int ordinal, HttpContext context,
        KernelRunReader reader, KernelRuns runs, IActivityInspectionContextAsync inspection, NormalizedPrincipalValidator principals,
        [FromServices] IPermissionAuthorizationService authorization, TimeProvider clock) =>
        WithBudgetAsync(context, clock, async token =>
        {
            if (revision <= 0 || ordinal <= 0 || KernelRunOperatorCaller.Read(context.User, principals) is not { } caller ||
                !caller.Matches(runs.Tenant))
                return Results.NotFound();

            var run = await ReadAuthorizedRunAsync(workflowExecutionId, reader, inspection, token);
            if (run is null) return Results.NotFound();
            var permission = new PermissionEvaluationContext(caller.Principal, WorkflowRuntimePermissions.WorkflowRuntimeManage, caller.Tenant, run.State);
            if (!(await authorization.AuthorizeAsync(permission, token)).Succeeded) return Results.NotFound();
            return await runs.EraseAssignmentAsync(run.View.Header.Ref, revision, ordinal, token)
                ? Results.NoContent()
                : Results.NotFound();
        });

    private static async ValueTask<KernelRunReader.Run?> ReadAuthorizedRunAsync(string workflowExecutionId, KernelRunReader reader,
        IActivityInspectionContextAsync authorization, CancellationToken token) =>
        await reader.GetAsync(workflowExecutionId, token) is { IsolatedReads: null } run &&
        await authorization.CanInspectStructureAsync(run.State, token) ? run : null;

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


internal sealed class KernelAssignmentHistoryCapabilitySource(KernelRuns runs) : IApiCapabilitySource
{
    public async ValueTask<IReadOnlyCollection<ApiCapabilityDeclaration>> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
        await runs.SupportsAssignmentCaptureAsync(cancellationToken)
            ? [new(RuntimeApiCapabilities.CapabilityId, 1,
                [new("workflow-history-variable-assignments", KernelAssignmentHistory.Route, templated: true),
                    new("workflow-history-variable-assignment-payload", KernelAssignmentHistory.Route + "/{revision}/{ordinal}/payload", templated: true)],
                $"{WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner}.AssignmentCapture")]
            : [];
}
