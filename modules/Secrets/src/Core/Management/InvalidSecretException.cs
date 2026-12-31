namespace Elsa.Secrets.Core.Management;

/// <summary>Thrown when a caller names, describes or searches for a secret in a way that is not accepted.</summary>
public sealed class InvalidSecretException(string? message) : ArgumentException(message);
