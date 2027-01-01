using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Management.List;

internal sealed class ListConnections(IConnectionStore store)
{
    public async Task<IReadOnlyList<ConnectionMetadata>> HandleAsync(string tenantId, ConnectionQuery? query, CancellationToken cancellationToken)
    {
        IReadOnlyList<ConnectionDocument> documents;
        try
        {
            documents = await store.ListAsync(tenantId, query, cancellationToken);
        }
        catch (Exception exception) when (StoreFaults.IsStoreFault(exception))
        {
            throw StoreFaults.Failed(connectionName: null, exception);
        }

        return documents.Select(document => document.ToMetadata()).ToArray();
    }
}
