namespace Elsa.Secrets.Management;

/// <summary>The request of every operation that needs only the name in its route.</summary>
public sealed record SecretByName(string Name);
