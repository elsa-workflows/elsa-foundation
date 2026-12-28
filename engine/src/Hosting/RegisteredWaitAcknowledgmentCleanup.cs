using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Persistence;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Hosting;

internal sealed class RegisteredWaitAcknowledgmentCleanup(IServiceScopeFactory scopes, PersistenceScope persistenceScope,
    BoundScope tenant, IActorCommittedRetirementReads retirements, ILogger<RegisteredWaitAcknowledgmentCleanup> logger)
{
    internal async Task RunAsync(CancellationToken token)
    {
        const int pageSize = 64;
        var after = string.Empty;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
                if (scope.ServiceProvider.GetService<IRegisteredWaitAcknowledgments>() is not { } store) return;
                var page = await store.ReadPageAsync(tenant.Tenant, after, pageSize, token);
                foreach (var run in page.GroupBy(marker => marker.RunReference, StringComparer.Ordinal))
                {
                    if (await retirements.HasCommittedRetirementAsync(tenant, new(run.Key), token))
                        await store.RemoveRetiredMarkersAsync(tenant.Tenant, run.Key, run.Select(marker => marker.Id).ToArray(), token);
                }
                after = page.Count == pageSize ? page[^1].Id : string.Empty;
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(error, "Could not reconcile acknowledged wait receipts for tenant {Tenant}.", tenant.Tenant);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }

            try { await Task.Delay(after.Length == 0 ? TimeSpan.FromMinutes(1) : TimeSpan.FromSeconds(1), token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        }
    }
}
