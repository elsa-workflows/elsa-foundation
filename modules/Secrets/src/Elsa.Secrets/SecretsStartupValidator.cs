using CShells.Lifecycle;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Secrets;

/// <summary>Checks the writable store, audit caller and query visibility before the host or shell accepts requests.</summary>
internal sealed class SecretsStartupValidator(
    IOptions<SecretsOptions> options,
    ISecretStoreRegistry stores,
    IServiceScopeFactory scopes,
    ILogger<SecretsStartupValidator>? logger = null) : IHostedService, IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken = default) => StartAsync(cancellationToken);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DefaultWritableSecretStore.GetRequiredWritable(stores, options.Value.DefaultWritableStoreName);

        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SecretAuditTrail>();
        var inventory = scope.ServiceProvider.GetRequiredService<SecretInventoryScope>();
        if (logger is null)
            return;

        foreach (var handler in inventory.GetHandlersMissingPolicy())
            logger.LogWarning(
                "Secrets browsing is unavailable. {Handler} may restrict individual names. Register {Policy} to filter the query before paging.",
                handler.FullName, nameof(ISecretNameVisibility));
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
