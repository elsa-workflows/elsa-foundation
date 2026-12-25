using Elsa.Connections.Core;

namespace Elsa.Connections.Management.List;

public sealed class ConnectionPickerResponse
{
    public IReadOnlyList<ConnectionMetadata> Items { get; set; } = [];
}
