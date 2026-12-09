using System.Text.Json;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Api.Capabilities.Models;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Capabilities;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>
/// Cancels a running or suspended kernel run. It sends the foundation's Terminate operator for the run's selected revision,
/// as Delete does for an active run, and answers once the run reads as Cancelled.
/// </summary>
internal sealed class KernelRunCancellation(KernelRunReader runs, KernelRuns foundation, KernelOperatorIngress operators,
    NormalizedPrincipalValidator principals, IPermissionAuthorizationService authorization, TimeProvider clock)
{
    internal const string Route = "runtime/workflows/instances/{workflowExecutionId}/cancel";
    internal const string Cancelled = "Cancelled";
    private const int Attempts = 3;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);
    private readonly TimeProvider _clock = clock;

    internal sealed record CancellationView(string WorkflowExecutionId, string Status);

    internal static void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost(Route, static (string workflowExecutionId, HttpContext context) => CancelAsync(workflowExecutionId, context))
            .WithOwner(WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("CancelWorkflowRun")
            .Produces<CancellationView>();

    private static async Task<IResult> CancelAsync(string workflowExecutionId, HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.RequestServices.GetService<KernelRunCancellation>() is not { } cancellation) return Results.NotFound();
        using var deadline = new CancellationTokenSource(Budget, cancellation._clock);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, deadline.Token);
        try { return await cancellation.CancelAsync(workflowExecutionId, context, budget.Token); }
        catch (Exception error) when (!context.RequestAborted.IsCancellationRequested &&
            (error is TimeoutException || error is OperationCanceledException && deadline.IsCancellationRequested))
        {
            return Unconfirmed(UnsettledDetail);
        }
    }

    private async Task<IResult> CancelAsync(string workflowExecutionId, HttpContext context, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(workflowExecutionId) ||
            KernelRunOperatorCaller.Read(context.User, principals) is not { } caller || !caller.Matches(foundation.Tenant))
            return Results.NotFound();

        var binding = foundation.Tenant;
        // Each pass reads the run first, so the last Terminate's outcome is read before the attempts run out. The caller is
        // authorized once, on the first read: a later read only reports what this request did, so a policy that denies
        // managing an ended run cannot turn a cancellation that happened into a missing run.
        for (var attempt = 0; ; attempt++)
        {
            if (await ReadAsync(workflowExecutionId, attempt == 0 ? caller : null, token) is not { } view) return Results.NotFound();
            switch (view.Header.Status)
            {
                case ActorStatus.Cancelled:
                    return Results.Ok(new CancellationView(workflowExecutionId, Cancelled));
                case not ActorStatus.Running when view.Park is not null:
                    return Refused("This run is parked after a fault. Recover or delete it; only running or suspended runs can be cancelled.");
                case not ActorStatus.Running:
                    return Refused("This run has already ended. Only running or suspended runs can be cancelled.");
            }
            if (attempt == Attempts)
                return Unconfirmed(ChangedDetail);
            if (view.Selection is not { } selection)
                return Refused("The run could not be cancelled yet. Refresh the run to check its status, then try again.");

            var actor = view.Header.Ref;
            var ingress = await operators.Open((scope, target, operation) =>
                scope.Tenant == binding.Tenant && target == actor && operation == Kinds.Terminate, token);
            var expires = checked(await operators.ReadClock(token) + (long)Budget.TotalMilliseconds);
            var reply = await ingress.RequestAsync(binding, new Target.Ref(actor), Guid.NewGuid().ToString("N"), Kinds.Terminate,
                JsonSerializer.Serialize(new OperatorCommand(selection, ExpectedTarget: actor)), null, new(null, expires), token);

            // A settled Terminate, or a selection another operation moved on, is read again: the run's state answers.
            if (reply is { Error: null, Item: "terminated" or "terminated and kept" } or { Error: "stale selection" or "parked" })
                continue;
            // A foundation timeout can come before or after it admitted the Terminate, so the outcome is unknown.
            if (reply is { Error: "timeout" }) return Unconfirmed(UnsettledDetail);
            return Refused("The run could not be cancelled yet. Refresh the run to check its status, then try again.");
        }
    }

    /// <summary>Reads the production run; with a caller, only when that caller may manage it.</summary>
    private async Task<ActorView?> ReadAsync(string workflowExecutionId, KernelRunOperatorCaller? caller, CancellationToken token)
    {
        // An isolated Test Run stops through its own scope, never through the production run routes.
        if (await runs.GetAsync(workflowExecutionId, token) is not { View: { } view, IsolatedReads: null } run) return null;
        if (caller is null) return view;
        var permission = new PermissionEvaluationContext(caller.Principal, WorkflowRuntimePermissions.WorkflowRuntimeManage, caller.Tenant, run.State);
        return (await authorization.AuthorizeAsync(permission, token)).Succeeded ? view : null;
    }

    internal const string UnsettledDetail = "The cancellation did not settle in time. Refresh the run to check its status, then try again.";
    internal const string ChangedDetail = "The run changed while it was being cancelled. Refresh the run to check its status, then try again.";

    private static IResult Refused(string detail) =>
        Results.Problem(detail, statusCode: StatusCodes.Status409Conflict, title: "The run was not cancelled");

    /// <summary>A Terminate may already have been sent, so the outcome is unknown: not a refusal.</summary>
    internal static IResult Unconfirmed(string detail) =>
        Results.Problem(detail, statusCode: StatusCodes.Status503ServiceUnavailable, title: "The cancellation was not confirmed");
}

internal sealed class KernelRunCancellationCapabilitySource : IApiCapabilitySource
{
    internal const string Link = "workflow-instance-cancel";

    public ValueTask<IReadOnlyCollection<ApiCapabilityDeclaration>> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyCollection<ApiCapabilityDeclaration>>([
            new(RuntimeApiCapabilities.CapabilityId, 1,
                [new(Link, KernelRunCancellation.Route, templated: true)],
                $"{WorkflowsRuntimeKernelRetainedApiFeature.RouteOwner}.Cancellation")]);
}
