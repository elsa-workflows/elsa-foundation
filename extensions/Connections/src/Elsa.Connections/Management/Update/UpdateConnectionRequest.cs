using Elsa.Connections.Core.Management;

namespace Elsa.Connections.Management.Update;

internal sealed class UpdateConnectionRequest
{
    public string? DisplayName { get; set; }
    public IDictionary<string, string>? Settings { get; set; }
    public IDictionary<string, ConnectionSecretFieldInput>? SecretFields { get; set; }
    public ICollection<string>? Tags { get; set; }
}
