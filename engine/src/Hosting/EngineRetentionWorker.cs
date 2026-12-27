using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>
/// Deletes the tenant's ended runs whose retention window has passed: once a minute, page after page until none is left. Every
/// node does so, and a run that two nodes look at is deleted once.
/// </summary>
internal sealed class EngineRetentionWorker(IActorRetentionPolicies policies, IActorType actor, BoundScope tenant,
    Func<CancellationToken, ValueTask<bool>> activate, Func<CancellationToken, ValueTask<bool>> refresh, Action unavailable,
    TimeProvider clock, ILogger<EngineRetentionWorker> logger)
{
    // One transaction deletes a page. The wait after it leaves the database to the running workflows.
    private const int PageSize = 100;
    private static readonly TimeSpan BetweenPages = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan BetweenSweeps = TimeSpan.FromMinutes(1);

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
                catch (Exception error) when (!token.IsCancellationRequested &&
                    (error is OperationCanceledException || DatabaseFailures.IsTemporary(error)))
                {
                    logger.LogWarning(error, "Engine retention failed for tenant {Tenant}. The sweep will retry.", tenant.Tenant);
                }

                await Task.Delay(BetweenSweeps, clock, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            unavailable();
            logger.LogError(error, "Engine retention stopped for tenant {Tenant}. Restart the shell after correcting the fault.", tenant.Tenant);
        }
    }

    private async Task SweepAsync(CancellationToken token)
    {
        ActorRetentionCursor? from = null;
        var unreadable = 0;
        // A manager can change the windows while a long sweep runs.
        while (await refresh(token))
        {
            var page = await policies.DeleteExpiredAsync(tenant, actor, PageSize, from, token);
            unreadable += page.Unreadable;
            from = page.Next;
            if (from is null) break;
            await Task.Delay(BetweenPages, clock, token);
        }
        if (unreadable > 0)
            logger.LogWarning("Engine retention keeps {Count} expired runs of tenant {Tenant}: their workflow could not say whether they may go.",
                unreadable, tenant.Tenant);
    }
}
