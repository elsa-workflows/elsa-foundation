using CShells.Lifecycle;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Foundation.Hosting.Reloading;

/// <summary>Tells the host which generation of a shell starts with the settings that it was composed from.</summary>
internal sealed class TakeSettingsVersion(ShellReload host, IServiceProvider services) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        // The container of the host holds this initializer too, and has no shell to inject.
        host.Starting(services.GetRequiredService<IShell>());
        return Task.CompletedTask;
    }
}
