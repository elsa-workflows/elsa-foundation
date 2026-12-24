using Elsa.Connections.Core;

namespace Elsa.Connections.Management.List;

public sealed class ListConnectionsResponse
{
    public IReadOnlyList<ConnectionMetadata> Items { get; set; } = [];
}
