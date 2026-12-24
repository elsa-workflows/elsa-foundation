using System.Data.Common;
using System.Diagnostics;
using Kernel.Foundation.Contracts;
using Kernel.WorkflowActor;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>
/// Deletes the tenant's ended runs whose retention window has passed: once a minute, page after page until none is left. Every
/// node does so, and a run that two nodes offer is deleted once.
/// </summary>
internal sealed class KernelRetentionWorker(RetentionPass pass, IActorReads reads, BoundScope tenant, Func<CancellationToken, ValueTask<bool>> activate,
    Func<CancellationToken, ValueTask<bool>> refresh, Action unavailable, ILogger<KernelRetentionWorker> logger)
{
    private static readonly TimeSpan BetweenSweeps = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan BetweenLooks = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan LongestPage = TimeSpan.FromSeconds(5);
    private static readonly ActorStatus[] Ended = [ActorStatus.Finished, ActorStatus.Cancelled, ActorStatus.Faulted];

    internal async Task RunAsync(CancellationToken token)
    {
        var activated = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (!activated)
                    {
                        await activate(token);
                        activated = true;
                    }
                    foreach (var status in Ended) await SweepAsync(status, token);
                }
                catch (Exception error) when (error is DbException { IsTransient: true } or TimeoutException)
                {
                    logger.LogWarning(error, "Kernel retention failed for tenant {Tenant}. The sweep will retry.", tenant.Tenant);
                }

                await Task.Delay(BetweenSweeps, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            unavailable();
            logger.LogError(error, "Kernel retention stopped for tenant {Tenant}. Restart the shell after correcting the fault.", tenant.Tenant);
        }
    }
    private async Task SweepAsync(ActorStatus status, CancellationToken token)
    {
        PageToken? next = null;
        do
        {
            // A manager can change the windows while a long sweep runs.
            if (!await refresh(token)) return;
            var page = await pass.RunAsync(tenant, status, next, token);
            if (page.Last is not { } last) return;
            await WaitUntilDeletedAsync(last, token);
            next = page.Next;
        } while (next is not null);
    }

    // The owners delete at their own pace, between the runs they serve, so the next page waits for this one. A run can also
    // refuse its deletion, so the wait ends.
    private async Task WaitUntilDeletedAsync(ActorRef run, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        while (await reads.GetAsync(tenant, run, token) is not null && Stopwatch.GetElapsedTime(started) < LongestPage)
            await Task.Delay(BetweenLooks, token);
    }
}
