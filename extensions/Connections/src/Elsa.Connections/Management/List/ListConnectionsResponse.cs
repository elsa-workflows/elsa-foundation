using Elsa.Connections.Core;

namespace Elsa.Connections.Management.List;

internal sealed class ListConnectionsResponse
{
    public IReadOnlyList<ConnectionMetadata> Items { get; set; } = [];
}
