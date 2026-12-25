using Elsa.Connections.Core.Authorization;

namespace Elsa.Connections.Authorization;

internal sealed class NullConnectionPermissionGate : IConnectionPermissionGate
{
    public ValueTask EnsureManageAsync(string tenantId, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    public ValueTask EnsureTestAsync(string tenantId, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    public ValueTask EnsureBindSecretAsync(string tenantId, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;
}
