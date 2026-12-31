namespace Elsa.Secrets.Core.Management;

/// <summary>Thrown when another writer saved the secret between this operation's load and its save.</summary>
public sealed class SecretChangedException() : InvalidOperationException("Secret changed concurrently.");
