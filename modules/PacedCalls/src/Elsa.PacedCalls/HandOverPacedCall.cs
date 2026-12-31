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
            // Not every database driver ends when its token is cancelled. An attempt that is left behind does no harm: the store
            // takes a call once, and a call whose workflow no longer waits is dropped.
            if (await Task.Run(() => StoreAsync(call, endpoint, context.RunId, waitId, attempt.Token), CancellationToken.None).WaitAsync(attempt.Token) is { } result)
                return result;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            // The workflow keeps waiting while the database is away, and asks again.
            logger.LogWarning(error, "Call {CallId} can't be stored yet.", call.Id);
        }
        await Task.Delay(RetryDelay, time, cancellationToken);
        return HandOverResult.TryAgain;
    }

    /// <summary>Returns nothing when it is too early to tell.</summary>
    private async Task<HandOverResult?> StoreAsync(CallToHandOver call, LocalEndpoint endpoint, string runId, string waitId, CancellationToken cancellationToken)
    {
        switch ((await waits.FindAsync(runId, waitId, cancellationToken)).State)
        {
            case WaitState.Opening:
                await store.AddAsync(new(call.Id, runId, waitId, call.Request), endpoint.Endpoint, cancellationToken);
                endpoint.Wake();
                return HandOverResult.Done;
            case WaitState.Parked:
                return null;
            default:
                return HandOverResult.Refused;
        }
    }
}
