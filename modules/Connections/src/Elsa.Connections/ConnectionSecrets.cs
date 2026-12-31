using Elsa.Connections.Core;
using Elsa.Secrets.Core.Management;

namespace Elsa.Connections;

internal sealed class ConnectionSecrets(ManagedSecrets credentials)
{
    public ManagedSecrets Credentials { get; } = credentials;

    public static ManagedSecretField Field(ConnectionDefinition owner, string fieldName) =>
        new(owner.TenantId, owner.Name, owner.IncarnationId, fieldName.Trim().ToLowerInvariant())
        {
            DisplayName = $"{owner.Name} {fieldName}"
        };
}
