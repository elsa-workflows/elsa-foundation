using CShells.Lifecycle;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Secrets;

/// <summary>Checks the writable store and reports missing query visibility before the host or shell accepts requests.</summary>
internal sealed class SecretsStartupValidator(
    IOptions<SecretsOptions> options,
    ISecretStoreRegistry stores,
    IServiceScopeFactory scopes,
    IServiceProviderIsService registrations,
    ILogger<SecretsStartupValidator>? logger = null) : IHostedService, IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken = default) => StartAsync(cancellationToken);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DefaultWritableSecretStore.GetRequiredWritable(stores, options.Value.DefaultWritableStoreName);
        if (logger is null || registrations.IsService(typeof(ISecretNameVisibility)))
            return;

        await using var scope = scopes.CreateAsyncScope();
        foreach (var handler in scope.ServiceProvider.GetServices<IPermissionResourceHandler>())
        {
            if (SecretInventoryScope.MayRestrictNames(handler))
                logger.LogWarning(
                    "Secrets browsing is unavailable. {Handler} may restrict individual names. Register {Policy} to filter the query before paging.",
                    handler.GetType().FullName, nameof(ISecretNameVisibility));
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
