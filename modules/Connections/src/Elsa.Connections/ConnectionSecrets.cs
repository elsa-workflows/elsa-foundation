using Elsa.Connections.Core;
using Elsa.Connections.Core.OAuth;
using Elsa.Secrets.Core.Management;

namespace Elsa.Connections;

internal sealed class ConnectionSecrets(ManagedSecrets credentials)
{
    public const string Prefix = "connection";

    public ManagedSecrets Credentials { get; } = credentials;

    /// <summary>True for the name of the secret that holds the tokens of any connection, this one included.</summary>
    public static bool IsGrant(string secretName)
    {
        var name = secretName.Trim();
        return name.StartsWith($"{Prefix}:", StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith($":{OAuthGrantFields.Grant}", StringComparison.OrdinalIgnoreCase);
    }

    public static ManagedSecretField Field(ConnectionDefinition owner, string fieldName) =>
        new(owner.TenantId, owner.Name, owner.IncarnationId, fieldName.Trim().ToLowerInvariant())
        {
            DisplayName = $"{owner.Name} {fieldName}"
        };
}
