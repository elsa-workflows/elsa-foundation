namespace Elsa.Secrets.Core.Stores;

public sealed record SecretStoreDescriptor(
    string Name,
    string DisplayName,
    string Description,
    SecretStoreCapabilities Capabilities,
    bool IsReadOnly);
