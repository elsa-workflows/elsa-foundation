using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Workflows.Runtime.KernelHosting;

internal sealed class KernelJobRunner(KernelShellRuntime runtime) : IJobRunner
{
    public Task RunAsync(string reference, CancellationToken cancellationToken) => runtime.RunJobAsync(reference, cancellationToken);
}
