using Elsa.Connections.Core;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Management.Get;

internal sealed class GetConnection(IConnectionRepository repository)
{
    public async ValueTask<ConnectionMetadata?> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        var document = await repository.FindAsync(tenantId, ConnectionName.Normalize(name), cancellationToken);
        return document is null ? null : document.ToMetadata();
    }
}
