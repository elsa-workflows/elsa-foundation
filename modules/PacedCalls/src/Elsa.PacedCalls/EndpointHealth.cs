using Elsa.PacedCalls.Core;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.PacedCalls;

/// <summary>Finds out whether a closed endpoint is back, with the health check of its handler.</summary>
internal sealed class EndpointHealth(IServiceScopeFactory scopes, PersistenceScope tenant, TimeProvider time, ILogger<EndpointHealth> logger)
{
    /// <summary>Checks the endpoint when it is closed and this host gets the turn. Returns whether the endpoint is up again.</summary>
    public async Task<bool> CheckAsync(IPacedCallStore store, LocalEndpoint endpoint, CancellationToken cancellationToken)
    {
        if (!endpoint.Endpoint.HasHealthCheck || !await store.StartHealthCheckAsync(endpoint.Endpoint, cancellationToken)) return false;
        var isUp = await IsUpAsync(endpoint, cancellationToken);
        await store.SettleHealthCheckAsync(endpoint.Endpoint, isUp, cancellationToken);
        return isUp;
    }

    private async Task<bool> IsUpAsync(LocalEndpoint endpoint, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(endpoint.Endpoint.CallTimeout, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await using var scope = await scopes.CreateAsyncScopeAsync(tenant);
            var check = (IPacedHealthCheck)scope.ServiceProvider.GetRequiredService(endpoint.Handler);
            return await Task.Run(() => check.IsUpAsync(either.Token), either.Token).WaitAsync(either.Token);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(error, "The health check of {Endpoint} found it down.", endpoint.Endpoint.Name);
            return false;
        }
    }
}
