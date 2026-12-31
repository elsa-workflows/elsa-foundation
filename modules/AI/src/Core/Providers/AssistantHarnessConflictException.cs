namespace Elsa.AI.Core.Providers;

/// <summary>
/// Thrown when more than one assistant harness/provider is registered in a composition. Exactly one
/// <see cref="IAssistantProvider"/> may be enabled at a time.
/// </summary>
public sealed class AssistantHarnessConflictException(IReadOnlyCollection<string> providerIds)
    : InvalidOperationException($"More than one assistant harness is enabled: {string.Join(", ", providerIds)}. Enable exactly one.")
{
    public IReadOnlyCollection<string> ProviderIds { get; } = providerIds;
}
