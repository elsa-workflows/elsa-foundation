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
internal sealed class KernelRetentionWorker(RetentionPass pass, BoundScope tenant, Func<CancellationToken, ValueTask<bool>> activate,
    Func<CancellationToken, ValueTask<bool>> refresh, Action unavailable, ILogger<KernelRetentionWorker> logger)
{
    private static readonly TimeSpan BetweenSweeps = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan BetweenLooks = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(1);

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
                    await SweepAsync(token);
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

    // One page of each status in turn, so a status that never runs out does not hold up the others.
    private async Task SweepAsync(CancellationToken token)
    {
        Queue<(ActorStatus Status, PageToken? From)> pages = new([(ActorStatus.Finished, null), (ActorStatus.Cancelled, null), (ActorStatus.Faulted, null)]);
        while (pages.TryDequeue(out var current))
        {
            // A manager can change the windows while a long sweep runs.
            if (!await refresh(token)) return;
            var page = await pass.RunAsync(tenant, current.Status, current.From, token);
            if (page.Last is not null && page.Next is { } next) pages.Enqueue((current.Status, next));
        }
    }

    // The owners delete at their own pace, between the runs they serve. A run can also refuse its deletion, so the wait ends.
    internal static async Task WaitUntilDeletedAsync(IActorReads reads, BoundScope tenant, IReadOnlyList<ActorRef> runs, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        foreach (var run in runs)
            while (await reads.GetAsync(tenant, run, token) is not null)
            {
                if (Stopwatch.GetElapsedTime(started) >= LongestWait) return;
                await Task.Delay(BetweenLooks, token);
            }
    }
}
