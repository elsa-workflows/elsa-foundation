using Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Exposes the registrations the transitional kernel can admit.</summary>
internal sealed class KernelActivityRegistry(IEnumerable<ActivityRegistration> registrations, IEnumerable<IActivitySource> sources) : IActivityRegistry
{
    private readonly ActivityRegistry _declared = new(registrations, sources);

    public IReadOnlyList<ActivityRegistration> All => _declared.All.Select(WithKernelAvailability).ToArray();

    public ActivityRegistration? Find(string type, string version) =>
        _declared.Find(type, version) is { } registration ? WithKernelAvailability(registration) : null;

    private static ActivityRegistration WithKernelAvailability(ActivityRegistration registration) =>
        registration.Unavailable is not null || LegacyActivitySource.BridgeFor(registration) is not null
            ? registration
            : new(registration.Descriptor, registration.Create,
                $"This host does not run the implementation registered for {registration.Descriptor.Type} {registration.Descriptor.Version} yet.",
                registration.KeyPrefix);
}
