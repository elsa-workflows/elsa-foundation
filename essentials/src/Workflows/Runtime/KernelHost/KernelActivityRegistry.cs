using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;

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
        IReadOnlyList<(string Slot, string Child)> children, out string? refusal)
    {
        refusal = null;
        if (services is null || registration.Create(services) is not CompositeActivity activity) return [];
        activity.TryGetPublicationStartChildren(structure, inputs.ToHashSet(StringComparer.Ordinal), children, out var entries, out refusal);
        return entries;
    }

    internal StructuralPreparation? Prepare(ExecutableNode node) =>
        services?.GetServices<IStructuralStartEntryProvider>()
            .SingleOrDefault(provider => StringComparer.Ordinal.Equals(provider.StructureKind, node.Structure?.Kind))
            ?.Prepare(node);

    // Waiting activities on the public contract still need the engine's generic waits.
    private static ActivityRegistration WithKernelAvailability(ActivityRegistration registration) =>
        registration.Unavailable is not null || LegacyActivitySource.BridgeFor(registration) is not null ||
        registration.Descriptor.Kind is ActivityKind.Composite or ActivityKind.Leaf
            ? registration
            : new(registration.Descriptor, registration.Create,
                $"This host does not run the implementation registered for {registration.Descriptor.Type} {registration.Descriptor.Version} yet.",
                registration.KeyPrefix);
}
