using Elsa.Tasks.Core;
using Elsa.Workflows.Runtime.Http.Contracts;

namespace Elsa.Workflows.Runtime.Http.Tasks;

/// <summary>
/// Loads the per-shell HTTP route table at startup. The table lives in memory, so a new host serves no standalone
/// route until this has run.
/// </summary>
public sealed class UpdateRouteTableStartupTask(IHttpEndpointRouteTableSynchronizer synchronizer) : IStartupTask
{
    public Task ExecuteAsync(CancellationToken cancellationToken) =>
        synchronizer.ConvergeAsync(cancellationToken).AsTask();
}
