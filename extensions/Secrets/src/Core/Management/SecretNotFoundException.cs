namespace Elsa.Secrets.Core.Management;

/// <summary>Thrown when an operation needs a secret that the tenant does not have, or that is deleted.</summary>
public sealed class SecretNotFoundException() : InvalidOperationException("Secret not found.");
