namespace Elsa.Secrets.Core.Scopes;

/// <summary>Advisory metadata for a scope that a host or module can suggest when creating a secret.</summary>
public sealed record SecretScopeDescriptor(
    string Name,
    string DisplayName,
    string? Description = null,
    string? Source = null);
