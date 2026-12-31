using CShells.Lifecycle;

namespace Elsa.UserTasks;

internal sealed class StartUserTasks(UserTaskRelay relay) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken) => relay.StartAsync(cancellationToken);
}

internal sealed class StopUserTasks(UserTaskRelay relay) : IShellTerminator
{
    public Task TerminateAsync(CancellationToken cancellationToken) => relay.StopAsync(cancellationToken);
}
