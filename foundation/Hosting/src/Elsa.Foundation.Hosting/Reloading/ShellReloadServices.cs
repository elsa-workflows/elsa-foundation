using CShells.Lifecycle;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Foundation.Hosting.Reloading;

internal static class ShellReloadServices
{
    /// <summary>Registers what a host needs to reload its shells. The host shares its <see cref="ShellReload"/> with them.</summary>
    public static IServiceCollection AddShellReload(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddMetrics();
        services.AddSingleton<SettingsFiles>();
        services.AddSingleton<ShellReload>();
        return services.AddShellInitializer<TakeSettingsVersion>(LifecyclePhase.Prepare, order: 0);
    }
}
