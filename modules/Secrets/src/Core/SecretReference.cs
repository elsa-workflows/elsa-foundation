namespace Elsa.Secrets.Core;

public sealed record SecretReference(string Name, string? TypeName = null, string? Scope = null);
