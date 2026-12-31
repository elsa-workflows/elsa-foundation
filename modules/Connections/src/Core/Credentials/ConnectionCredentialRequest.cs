namespace Elsa.Connections.Core.Credentials;

public sealed class ConnectionCredentialRequest
{
    public required string TenantId { get; init; }
    public required string ConnectionName { get; init; }
    public required string FieldName { get; init; }
    public required string SourceKind { get; init; }
    public string? SecretName { get; init; }

    /// <summary>A managed field must resolve to a secret owned by this connection instance.</summary>
    public string? ExpectedSecretOwnerId { get; init; }

    public string? NamedCredentialName { get; init; }
    public required CredentialDestinations Destinations { get; init; }
    public string? Audience { get; init; }
}
