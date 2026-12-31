using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Runtime.Api.Endpoints;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Microsoft.AspNetCore.Http;

namespace Elsa.Workflows.Runtime.Api;

/// <summary>Bounds the time a run request may take, and answers "try again" when it runs out or the database is away.</summary>
internal static class EngineRequestBudget
{
    internal static readonly TimeSpan Length = TimeSpan.FromSeconds(5);

    internal static async Task<IResult> RunAsync(HttpContext context, TimeProvider clock, Func<CancellationToken, Task<IResult>> work,
        Func<IResult>? unavailable = null)
    {
        context.Response.Headers.CacheControl = "no-store";
        using var deadline = new CancellationTokenSource(Length, clock);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, deadline.Token);
        try { return await work(budget.Token); }
        catch (Exception error) when (!context.RequestAborted.IsCancellationRequested &&
            (DatabaseFailures.IsTemporary(error) || error is OperationCanceledException && deadline.IsCancellationRequested))
        {
            RuntimeHttpFaultRenderer.AdviseOnRetry(context, error, $"answering {context.GetEndpoint()?.DisplayName}");
            return unavailable?.Invoke() ?? Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }
}
