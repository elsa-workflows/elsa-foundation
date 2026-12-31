namespace Elsa.Connections.Core.Credentials;

/// <summary>Where a connection field gets its credential and where that credential may go. Never contains the credential.</summary>
/// <param name="Source">Identifies the secret or named credential, whatever its current value. Null when the field has no credential.</param>
public sealed record CredentialBinding(string? Source, CredentialDestinations Destinations);
