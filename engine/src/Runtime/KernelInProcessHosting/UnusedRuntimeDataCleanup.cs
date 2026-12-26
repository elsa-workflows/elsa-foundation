using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Once an hour, deletes the workflow executables that nothing needs any more, and old trigger deliveries. Every node does so.</summary>
internal sealed class UnusedRuntimeDataCleanup(IServiceScopeFactory scopes, PersistenceScope scope, TimeProvider clock,
    ILogger<UnusedRuntimeDataCleanup> logger)
{
    private const int PageSize = 100;
    // Leaves the database to the running workflows.
    private static readonly TimeSpan BetweenPages = TimeSpan.FromMilliseconds(100);
    // A node that starts first delivers the events that waited for it, and they can need an executable again.
    private static readonly TimeSpan BeforeFirstPass = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BetweenPasses = TimeSpan.FromHours(1);

    internal async Task RunAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(BeforeFirstPass, clock, token);
            while (true)
            {
                await TryAsync("workflow executables", DeleteExecutablesAsync, token);
                await TryAsync("trigger deliveries", DeleteDeliveriesAsync, token);
                await Task.Delay(BetweenPasses, clock, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task DeleteExecutablesAsync(CancellationToken token)
    {
        var (deleted, after) = (0, (string?)null);
        do
        {
            var page = await PageAsync(data => data.DeleteExecutablesAsync(after, PageSize, token), token);
            deleted += page.Deleted;
            after = page.Next;
        } while (after is not null);
        if (deleted > 0) logger.LogInformation("Deleted {Count} unused workflow executables of scope {Scope}.", deleted, scope.Value);
    }

    private async Task DeleteDeliveriesAsync(CancellationToken token)
    {
        while (await PageAsync(data => data.DeleteDeliveriesAsync(PageSize, token), token)) { }
    }

    private async Task<T> PageAsync<T>(Func<IUnusedRuntimeData, Task<T>> delete, CancellationToken token)
    {
        T result;
        await using (var services = await scopes.CreateAsyncScopeAsync(scope))
            result = await delete(services.ServiceProvider.GetRequiredService<IUnusedRuntimeData>());
        await Task.Delay(BetweenPages, clock, token);
        return result;
    }

    private async Task TryAsync(string what, Func<CancellationToken, Task> delete, CancellationToken token)
    {
        try { await delete(token); }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not delete the unused {What} of scope {Scope}. The next pass will retry.", what, scope.Value);
        }
    }
}
