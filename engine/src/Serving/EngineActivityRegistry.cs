using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Engine.Serving;

/// <summary>Exposes the registrations the engine can admit.</summary>
internal sealed class EngineActivityRegistry(IEnumerable<ActivityRegistration> registrations, IEnumerable<IActivitySource> sources,
    IServiceProvider? services = null) : IActivityRegistry
{
    private readonly ActivityRegistry _declared = new(registrations, sources);

    public IReadOnlyList<ActivityRegistration> All => _declared.All;

    public ActivityRegistration? Find(string type, string version) => _declared.Find(type, version);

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
        if (services is null || registration.Descriptor.Kind != ActivityKind.Composite || registration.Create(services) is not CompositeActivity activity) return [];
        activity.TryGetPublicationStartChildren(structure, inputs.ToHashSet(StringComparer.Ordinal), children, out var entries, out refusal);
        return entries;
    }

    internal StructuralPreparation? Prepare(ExecutableNode node) =>
        services?.GetServices<IStructuralStartEntryProvider>()
            .SingleOrDefault(provider => StringComparer.Ordinal.Equals(provider.StructureKind, node.Structure?.Kind))
            ?.Prepare(node);

}
