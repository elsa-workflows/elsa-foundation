using Elsa.Connections.Core;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Management.Get;

internal sealed class GetConnection(IConnectionStore store)
{
    public async Task<ConnectionMetadata?> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        var document = await store.FindByNameAsync(tenantId, ConnectionName.Normalize(name), cancellationToken);
        return document?.ToMetadata();
    }
}
