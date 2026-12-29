namespace Elsa.Secrets.Core.Types;

public sealed record SecretTypeDescriptor(
    string Name,
    string DisplayName,
    string Description,
    string EditorHint,
    IReadOnlyCollection<string> SupportedStoreNames);
