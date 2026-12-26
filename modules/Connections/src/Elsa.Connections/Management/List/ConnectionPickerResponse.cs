using Elsa.Connections.Core;

namespace Elsa.Connections.Management.List;

internal sealed class ConnectionPickerResponse
{
    public IReadOnlyList<ConnectionMetadata> Items { get; set; } = [];
}
