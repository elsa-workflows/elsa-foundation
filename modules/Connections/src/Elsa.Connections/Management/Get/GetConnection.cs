using Elsa.Connections.Core;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Management.Get;

internal sealed class GetConnection(IConnectionStore store)
{
    public async ValueTask<ConnectionMetadata?> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        var document = await store.FindAsync(tenantId, ConnectionName.Normalize(name), cancellationToken);
        return document?.ToMetadata();
    }
}
