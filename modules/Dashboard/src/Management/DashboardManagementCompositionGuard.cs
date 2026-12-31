using CShells.Lifecycle;
using Elsa.Studio.Dashboard.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Studio.Dashboard.Management;

internal sealed class DashboardManagementCompositionGuard(IServiceCollection services) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        services.ValidateDashboardManagement();
        return Task.CompletedTask;
    }
}
