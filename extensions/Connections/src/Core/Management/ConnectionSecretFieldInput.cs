namespace Elsa.Connections.Core.Management;

public sealed class ConnectionSecretFieldInput
{
    public string? SourceKind { get; set; }
    public string? ExistingSecretName { get; set; }
    public string? Value { get; set; }
    public string? NamedCredentialName { get; set; }
}
