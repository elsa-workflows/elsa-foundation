using CShells.Lifecycle;
using Elsa.AI.Core;

namespace Elsa.AI;

/// <summary>Runs the assistant's startup checks and graceful stop for each shell generation.</summary>
internal sealed class AssistantShellLifecycle(AssistantLifecycle lifecycle) : IShellInitializer, IShellTerminator
{
    public Task InitializeAsync(CancellationToken cancellationToken = default) => lifecycle.StartAsync(cancellationToken);

    public Task TerminateAsync(CancellationToken cancellationToken = default) => lifecycle.StopAsync(cancellationToken);
}
