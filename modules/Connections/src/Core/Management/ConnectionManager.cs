using Elsa.Connections.Core.Management.Create;
using Elsa.Connections.Core.Management.Delete;
using Elsa.Connections.Core.Management.Get;

namespace Elsa.Connections.Core.Management;

internal sealed class ConnectionManager(CreateConnection create, GetConnection get, DeleteConnection delete) : IConnectionManager
{
    public Task<ConnectionMetadata> CreateAsync(string tenantId, CreateConnectionRequest request, CancellationToken cancellationToken = default) => create.HandleAsync(tenantId, request, cancellationToken);
    public Task<ConnectionMetadata?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default) => get.HandleAsync(tenantId, name, cancellationToken);
    public Task<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default) => delete.HandleAsync(tenantId, name, cancellationToken);
}
