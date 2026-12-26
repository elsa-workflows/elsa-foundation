using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Core.Management;

public sealed class CreateConnectionRequest
{
    public string Name { get; set; } = "";
    public string? DisplayName { get; set; }
    public string TypeName { get; set; } = ConnectionTypeNames.Http;
    public string AuthScheme { get; set; } = HttpAuthSchemes.Bearer;
    public IDictionary<string, string> Settings { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IDictionary<string, ConnectionSecretFieldInput> SecretFields { get; set; } = new Dictionary<string, ConnectionSecretFieldInput>(StringComparer.Ordinal);
    public string Owner { get; set; } = ConnectionOwners.Tenant;
    public ICollection<string> Tags { get; set; } = [];
}
