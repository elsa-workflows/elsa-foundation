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

    public IReadOnlyList<ActivityRegistration> All => _declared.All;

    public ActivityRegistration? Find(string type, string version) => _declared.Find(type, version);

    private readonly Lazy<ITriggerIndex[]> _publishIndexes =
        new(() => services?.GetKeyedServices<ITriggerIndex>(TriggerReach.Publish).ToArray() ?? []);

    internal bool OwnsPublishStart(ActivityRegistration registration) => registration.KeyPrefix is { } prefix &&
        _publishIndexes.Value.Any(index => index.KeyPrefix == prefix && index.ActivityTypes.Contains(registration.Descriptor.Type));

    private readonly Lazy<IRegisteredActivityInputValidator[]> _inputValidators =
        new(() => services?.GetServices<IRegisteredActivityInputValidator>().ToArray() ?? []);

    internal void ValidateInputs(ExecutableNode node)
    {
        foreach (var validator in _inputValidators.Value)
            if (validator.Validate(node) is { } refusal)
                throw NativeMappingRefusedException.Binding(node.ExecutableNodeId, refusal.Input, refusal.Reason);
    }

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

}
