using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Management.Descriptors;

internal sealed class ConnectionDescriptorsResponse
{
    public IReadOnlyList<ConnectionTypeDescriptor> Types { get; set; } = [];
    public IReadOnlyList<AuthSchemeDescriptor> Schemes { get; set; } = [];
}
