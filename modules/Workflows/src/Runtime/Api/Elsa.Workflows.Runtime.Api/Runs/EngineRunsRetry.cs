using Elsa.Actors.Core;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Serialization.Core;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Runtime.Api.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Api;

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
    /// <param name="Status"><c>Requested</c>, <c>NothingToRetry</c>, <c>NotFound</c>, or <c>Busy</c> when the same request must be sent again.</param>
    /// <param name="ActivityCount">The activities that the run was asked to retry, by this request or by an earlier one with the same operation id.</param>
    internal sealed record RunView(string WorkflowExecutionId, string Status, int ActivityCount);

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
        var views = new List<RunView>();
        foreach (var id in request.WorkflowExecutionIds!.Distinct(StringComparer.Ordinal))
            views.Add(await RetryRunAsync(id, request, context, token));
        return Results.Ok(views);
    });

    private async Task<RunView> RetryRunAsync(string id, Request request, HttpContext context, CancellationToken token)
    {
        if (await recovery.ReadAuthorizedAsync(id, context, token) is not { } run) return new(id, "NotFound", 0);
        if (await recovery.ReadNativeCheckpointAsync(run.View.Header, token) is not { Status: ActorStatus.Running, Parked: false } checkpoint)
            return new(id, "NothingToRetry", 0);

        var ingress = await recovery.OpenRetriesAsync(run.View.Header.Ref, token);
        var requested = 0;
        foreach (var held in EngineParkRecovery.HeldFrames(checkpoint.State))
        {
            // All attempts of one activity share its operation key, so a repeated request doesn't retry an attempt that it started itself.
            var operation = JsonHashInput.Hash(new[] { request.OperationId!, held.OperationKey! });
            if (checkpoint.State.Retries?.ContainsKey(operation) != true &&
                (await recovery.SendRetryAsync(ingress, run, new(operation, held.Id, held.Intervention!.Id, request.Reason!), token)).Outcome ==
                AdmissionOutcome.Refused)
                return new(id, "Busy", requested);
            requested++;
        }
        return new(id, requested > 0 ? "Requested" : "NothingToRetry", requested);
    }
}
