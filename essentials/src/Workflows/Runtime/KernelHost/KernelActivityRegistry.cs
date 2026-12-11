using Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Exposes the registrations the transitional kernel can admit.</summary>
internal sealed class KernelActivityRegistry(IEnumerable<ActivityRegistration> registrations, IEnumerable<IActivitySource> sources) : IActivityRegistry
{
    private readonly ActivityRegistry _declared = new(registrations, sources);

    public IReadOnlyList<ActivityRegistration> All => _declared.All.Select(WithKernelAvailability).ToArray();

    public ActivityRegistration? Find(string type, string version) =>
        _declared.Find(type, version) is { } registration ? WithKernelAvailability(registration) : null;

    // A composite on the public contract runs through the engine's installed-composite node (spec 1265); a leaf or a waiting
    // activity on it does not run on this host yet.
    private static ActivityRegistration WithKernelAvailability(ActivityRegistration registration) =>
        registration.Unavailable is not null || LegacyActivitySource.BridgeFor(registration) is not null ||
        registration.Descriptor.Kind == ActivityKind.Composite
            ? registration
            : new(registration.Descriptor, registration.Create,
                $"This host does not run the implementation registered for {registration.Descriptor.Type} {registration.Descriptor.Version} yet.",
                registration.KeyPrefix);
}
