using Elsa.Actors.Core;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Serialization.Core;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Api.Runs;

/// <summary>Retries every failed activity that waits for a retry, in several runs at once. It doesn't wait for the runs to do so.</summary>
internal sealed class EngineRunsRetry(EngineParkRecovery recovery, TimeProvider clock)
{
    internal const string Route = "runtime/workflows/instances/retry";
    internal const int MaxRuns = 100;

    internal sealed record Request(IReadOnlyList<string>? WorkflowExecutionIds, string? OperationId, string? Reason)
    {
        internal bool IsValid => WorkflowExecutionIds is { Count: > 0 and <= MaxRuns } ids && !ids.Any(string.IsNullOrWhiteSpace) &&
            OperationId is { Length: > 0 and <= 128 } && Reason is { Length: > 0 and <= 1024 };
    }

    /// <summary>What the request did for one run.</summary>
    /// <param name="Status">
    /// <c>Requested</c>, <c>NothingToRetry</c>, <c>NotFound</c>, <c>Busy</c> when the same request must be sent again for this run,
    /// or <c>Failed</c> when an unexpected error, which is in the log, stopped it.
    /// </param>
    internal sealed record RunView(string WorkflowExecutionId, string Status);

    internal static void Map(IEndpointRouteBuilder routes) =>
        routes.MapPost(Route, static async (Request request, HttpContext context) =>
                context.RequestServices.GetService<EngineRunsRetry>() is { } retry ? await retry.RetryAsync(request, context) : Results.NotFound())
            .WithOwner(WorkflowsRuntimeApiFeature.FeatureName)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("RetryWorkflowRuns")
            .Produces<IReadOnlyList<RunView>>();

    private Task<IResult> RetryAsync(Request request, HttpContext context) => EngineRequestBudget.RunAsync(context, clock, async token =>
    {
        if (!request.IsValid)
            return Results.Problem($"Name 1 to {MaxRuns} runs, an operation id of at most 128 characters and a reason of at most 1024.",
                statusCode: StatusCodes.Status400BadRequest);
        var ingress = new Lazy<Task<IIngress>>(() => recovery.OpenRetriesAsync(token));
        var views = new List<RunView>();
        foreach (var id in request.WorkflowExecutionIds!.Distinct(StringComparer.Ordinal))
            views.Add(new(id, await TryRetryRunAsync(id, request, ingress, context, token)));
        return Results.Ok(views);
    });

    /// <summary>Keeps a problem with one run, and the end of the time for this request, from hiding what happened to the other runs.</summary>
    private async Task<string> TryRetryRunAsync(string id, Request request, Lazy<Task<IIngress>> ingress, HttpContext context, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            return await RetryRunAsync(id, request, ingress, context, token);
        }
        catch (Exception error) when (!context.RequestAborted.IsCancellationRequested)
        {
            if (token.IsCancellationRequested) return "Busy";
            const string operation = "retrying the failed activities of a run";
            if (DatabaseFailures.IsTemporary(error))
            {
                RuntimeHttpFaultRenderer.LogUnavailable(context, error, operation);
                return "Busy";
            }
            RuntimeHttpFaultRenderer.LogUnexpected(context, error, operation);
            return "Failed";
        }
    }

    private async Task<string> RetryRunAsync(string id, Request request, Lazy<Task<IIngress>> ingress, HttpContext context, CancellationToken token)
    {
        if (await recovery.ReadAuthorizedAsync(id, context, token) is not { } run) return "NotFound";
        if (await recovery.ReadNativeCheckpointAsync(run.View.Header, token) is not { Status: ActorStatus.Running, Parked: false } checkpoint)
            return "NothingToRetry";

        var status = "NothingToRetry";
        foreach (var held in EngineParkRecovery.HeldFrames(checkpoint.State))
        {
            // All attempts of one activity share its operation key, so a repeated request doesn't retry an attempt that it started itself.
            var operation = JsonHashInput.Hash(new[] { request.OperationId!, held.OperationKey! });
            if (checkpoint.State.Retries?.ContainsKey(operation) != true)
            {
                var admission = await recovery.SendRetryAsync(await ingress.Value, run,
                    new(operation, held.Id, held.Intervention!.Id, request.Reason!), request.OperationId!, token);
                if (EngineParkRecovery.IsBusy(admission)) return "Busy";
                // The run has ended since it was read.
                if (admission.Outcome == AdmissionOutcome.Refused) continue;
            }
            status = "Requested";
        }
        return status;
    }
}
