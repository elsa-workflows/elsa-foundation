namespace Elsa.Secrets.Core.Management;

/// <summary>Thrown when another writer saved the secret since the caller or this operation read it.</summary>
public sealed class SecretChangedException() : InvalidOperationException("Secret changed concurrently.");
