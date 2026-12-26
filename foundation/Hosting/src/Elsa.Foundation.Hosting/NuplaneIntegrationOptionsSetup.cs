using CShells.Nuplane;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Hosting;

/// <summary>
/// Refreshes the feature catalog after each reconcile that changed a package, and reloads the active shells with it unless
/// <c>Elsa:Shells:ReloadOnPackageChange</c> is <c>false</c>.
/// </summary>
internal sealed class NuplaneIntegrationOptionsSetup(
    IConfiguration configuration,
    ILogger<NuplaneIntegrationOptionsSetup> logger) : IConfigureOptions<NuplaneIntegrationOptions>
{
    private const string ReloadOnPackageChangeKey = "Elsa:Shells:ReloadOnPackageChange";

    public void Configure(NuplaneIntegrationOptions options)
    {
        options.RefreshTrigger = NuplaneRefreshTrigger.ChangedOrPending;
        options.AutoReload = !bool.TryParse(configuration[ReloadOnPackageChangeKey], out var reload) || reload;
        options.OnReloadResults = (results, _) => ShellReloadFailure.LogNuplaneReloadResults(results, logger);
    }
}
