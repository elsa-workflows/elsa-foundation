using System.Text.Json;
using Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Exposes the registrations the transitional kernel can admit.</summary>
internal sealed class KernelActivityRegistry(IEnumerable<ActivityRegistration> registrations, IEnumerable<IActivitySource> sources,
    IServiceProvider? services = null) : IActivityRegistry
{
    private readonly ActivityRegistry _declared = new(registrations, sources);

    public IReadOnlyList<ActivityRegistration> All => _declared.All.Select(WithKernelAvailability).ToArray();

    public ActivityRegistration? Find(string type, string version) =>
        _declared.Find(type, version) is { } registration ? WithKernelAvailability(registration) : null;

    internal IReadOnlyList<string> StartChildren(ActivityRegistration registration, JsonElement? structure, IEnumerable<string> inputs,
        IReadOnlyList<(string Slot, string Child)> children)
    {
        if (services is null || registration.Create(services) is not CompositeActivity activity) return [];
        if (activity is ICompositePublicationValidation validation)
            validation.ValidatePublication(new(structure, inputs.ToHashSet(StringComparer.Ordinal), children));
        return activity.StartChildren(structure);
    }

    // Waiting activities on the public contract still need the engine's generic waits.
    private static ActivityRegistration WithKernelAvailability(ActivityRegistration registration) =>
        registration.Unavailable is not null || LegacyActivitySource.BridgeFor(registration) is not null ||
        registration.Descriptor.Kind is ActivityKind.Composite or ActivityKind.Leaf
            ? registration
            : new(registration.Descriptor, registration.Create,
                $"This host does not run the implementation registered for {registration.Descriptor.Type} {registration.Descriptor.Version} yet.",
                registration.KeyPrefix);
}
