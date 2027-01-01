using Elsa.Connections.Core.Credentials;

namespace Elsa.Connections.Core;

public sealed class ConnectionSecretField
{
    public string FieldName { get; set; } = "";
    public string SourceKind { get; set; } = ConnectionCredentialSourceKinds.Secret;
    public string? SecretName { get; set; }
    public bool IsOwnedSecret { get; set; }
    public string? NamedCredentialName { get; set; }

    internal ConnectionSecretField Copy() => (ConnectionSecretField)MemberwiseClone();
}
