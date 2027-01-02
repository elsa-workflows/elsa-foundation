using Elsa.Activities;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Composition;
using Elsa.Workflows.Design.Core.Contracts;

namespace Elsa.Workflows.Design.Composition;

/// <summary>Bind only to the exact implementation that this host would run. Never infer facts from a similar name.</summary>
internal sealed class RegisteredContracts(
    IActivityRegistry registry, ClrActivityReconciliationSource source, IPayloadSerializer serializer,
    IActivityDefinitionHasher hasher, IEnumerable<IActivityStructureHandler> handlers)
{
    private readonly Dictionary<(string, string), IActivityStructureHandler> _handlers =
        handlers.ToDictionary(handler => (handler.Kind, handler.SchemaVersion));

    public IEnumerable<ActivityRegistration> Installed => registry.All.Where(registration =>
        registration.ImplementationType != null && registration.Descriptor.Presentation.IsDiscoverable);

    public static ActivityVersionKey Contract(ActivityRegistration registration) =>
        new(registration.Descriptor.Type, registration.Descriptor.Version.Split('+')[0]);

    public ActivityVersionKey? Bind(IActivityDefinitionVersion version)
    {
        var key = version.Definition.ActivityTypeKey;
        if (version.SourceKind != source.SourceKind || version.SourceId != source.SourceId ||
            version.DefinitionId != ActivityCatalogStableIds.DefinitionId(key) ||
            version.Definition.Id != version.DefinitionId || string.IsNullOrEmpty(version.Hash))
            return null;

        var registration = registry.Find(key, version.Version);
        if (registration?.ImplementationType == null || !registration.Descriptor.Presentation.IsDiscoverable)
            return null;
        var contract = Contract(registration);
        if (contract.Version != version.Version || version.Id != ActivityCatalogStableIds.VersionId(key, version.Version))
            return null;

        var entry = ClrActivityReconciliationSource.Describe(registration);
        var expected = new ActivityDefinitionVersionModel(version.Id, entry.Version, version.DefinitionId,
            entry.ProviderKey, entry.ProviderSchemaVersion, entry.ConsumerKey, entry.ConsumerSchemaVersion,
            serializer.SerializeToElement(entry.Descriptor), source.SourceKind, source.SourceId,
            version.Definition, entry.Inputs, entry.Outputs, entry.DesignFacets, entry.ExecutionType, string.Empty);
        return hasher.Hash(version.Definition, expected) == version.Hash &&
               hasher.Hash(version.Definition, version) == version.Hash ? contract : null;
    }

    public string? Slot(Occurrence owner, string property) => owner.Contract is { } contract
        ? registry.Find(contract.TypeKey, contract.Version)?.Descriptor.Slots.FirstOrDefault(s => s.Property == property)?.Key
        : null;

    public IReadOnlyList<Occurrence>? Children(Occurrence parent)
    {
        if (parent.Contract is not { } contract) return null;
        var descriptor = registry.Find(contract.TypeKey, contract.Version)?.Descriptor;
        if (descriptor == null) return null;
        if (descriptor.Structure is not { } expected)
            return parent.Node.Structure == null && descriptor.Kind != ActivityKind.Composite ? [] : null;
        if (parent.Node.Structure is not { } actual ||
            actual.Kind != expected.Kind || actual.SchemaVersion != expected.SchemaVersion)
            return null;
        return _handlers.GetValueOrDefault((expected.Kind, expected.SchemaVersion)) is IActivityExecutionProjection projection
            ? projection.ParticipatingChildren(parent)
            : null;
    }
}
