using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Management.List;

internal sealed class ListConnections(IConnectionStore store)
{
    public async ValueTask<IReadOnlyList<ConnectionMetadata>> HandleAsync(string tenantId, ConnectionQuery? query, CancellationToken cancellationToken)
    {
        var documents = await store.ListAsync(tenantId, query, cancellationToken);
        return documents.Select(document => document.ToMetadata()).ToArray();
    }
}
