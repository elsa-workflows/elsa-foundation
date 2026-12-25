using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Management.Create;
using Elsa.Connections.Management.Delete;
using Elsa.Connections.Management.Get;

namespace Elsa.Connections.Management;

internal sealed class ConnectionManager(CreateConnection create, GetConnection get, DeleteConnection delete) : IConnectionManager
{
    public ValueTask<ConnectionMetadata> CreateAsync(string tenantId, CreateConnectionRequest request, CancellationToken cancellationToken = default) => create.HandleAsync(tenantId, request, cancellationToken);
    public ValueTask<ConnectionMetadata?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default) => get.HandleAsync(tenantId, name, cancellationToken);
    public ValueTask<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default) => delete.HandleAsync(tenantId, name, cancellationToken);
}
