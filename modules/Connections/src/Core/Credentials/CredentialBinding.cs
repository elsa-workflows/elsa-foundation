namespace Elsa.Connections.Core.Credentials;

/// <summary>Where a connection field gets its credential, and where the connection sends its requests. Never contains the credential.</summary>
/// <param name="Source">Identifies the secret or named credential, whatever its current value. Null when the field has no credential.</param>
/// <param name="Requests">
/// Where a token that the scheme gets with the credential may go. Unlike <see cref="ConnectionCredentialRequest.Destinations"/>,
/// it leaves out the scheme's own endpoints.
/// </param>
public sealed record CredentialBinding(string? Source, CredentialDestinations Requests);
