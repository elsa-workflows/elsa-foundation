namespace Elsa.Weaver.Core.Providers;

/// <summary>
/// Thrown when more than one Weaver harness/provider is registered in a composition. Exactly one
/// <see cref="IWeaverProvider"/> may be enabled at a time.
/// </summary>
public sealed class WeaverHarnessConflictException(IReadOnlyCollection<string> providerIds)
    : InvalidOperationException($"More than one Weaver harness is enabled: {string.Join(", ", providerIds)}. Enable exactly one.")
{
    public IReadOnlyCollection<string> ProviderIds { get; } = providerIds;
}
