using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Workflows.Engine.Hosting;

internal sealed class EngineJobRunner(EngineShellRuntime runtime) : IJobRunner
{
    public Task RunAsync(string reference, CancellationToken cancellationToken) => runtime.RunJobAsync(reference, cancellationToken);
}
