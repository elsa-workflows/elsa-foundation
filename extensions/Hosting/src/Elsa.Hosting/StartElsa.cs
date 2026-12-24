using CShells.Lifecycle;
using Microsoft.Extensions.Hosting;

namespace Elsa.Hosting;

/// <summary>Starts Elsa with the host. A failure stops the host's start; CShells stops the shell with the host.</summary>
internal sealed class StartElsa(IShellRegistry shells) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => shells.GetOrActivateAsync(EmbeddedShell.Name, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
