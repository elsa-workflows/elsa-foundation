using Elsa.Activities;
using Elsa.PacedCalls.Core;
using Microsoft.Extensions.Logging;

namespace Elsa.PacedCalls;

/// <summary>Adds the call of a workflow to the store.</summary>
internal sealed class HandOverPacedCall(PacedEndpoints endpoints, IPacedCallStore store, IWorkflowWaits waits, TimeProvider time, ILogger<HandOverPacedCall> logger)
    : IJobHandler<CallToHandOver, HandOverResult>
{
    private static readonly TimeSpan StoreTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    public async ValueTask<HandOverResult> RunAsync(CallToHandOver call, JobContext context, CancellationToken cancellationToken)
    {
        if (context.WaitId is not { } waitId || endpoints.Find(call.Endpoint) is not { } endpoint) return HandOverResult.Refused;
        using var timeout = new CancellationTokenSource(StoreTimeout, time);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            switch ((await waits.FindAsync(context.RunId, waitId, attempt.Token)).State)
            {
                case WaitState.Opening:
                    await store.AddAsync(new(call.Id, context.RunId, waitId, call.Request), endpoint.Endpoint, attempt.Token);
                    endpoint.Wake();
                    return HandOverResult.Done;
                case WaitState.Parked:
                    break;
                default:
                    return HandOverResult.Refused;
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            // The workflow keeps waiting while the database is away, and asks again.
            logger.LogWarning(error, "Call {CallId} can't be stored yet.", call.Id);
        }
        await Task.Delay(RetryDelay, time, cancellationToken);
        return HandOverResult.TryAgain;
    }
}
