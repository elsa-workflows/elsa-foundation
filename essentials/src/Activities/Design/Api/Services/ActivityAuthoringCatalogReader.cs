using System.Text.Json;
using Elsa.Activities.Design.Api.Constants;
using Elsa.Activities.Design.Api.Contracts;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Options;
using Elsa.Activities.Design.Core.Stores;
using Elsa.Activities.Design.Persistence.Core.Filters;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Design.Api.Services;

/// <summary>The authoring catalog projection the Design endpoints dispatch to.</summary>
public sealed class ActivityAuthoringCatalogReader(
    IActivityDefinitionStore definitionStore,
    IActivityDefinitionVersionStore versionStore,
    IActivityAvailabilityEvaluator availabilityEvaluator,
    IActivityAvailabilitySettingsStore settingsStore,
    IEnumerable<IBuiltInAuthoringDescriptorProvider> builtInDescriptorProviders,
    IActivityFeatureAttributionResolver featureAttributionResolver,
    IWellKnownTypeRegistry? wellKnownTypeRegistry = null,
    IOptions<ActivityAvailabilityOptions>? availability = null,
    IActivityRegistry? activityRegistry = null) : IActivityAuthoringCatalogReader
{
    private static readonly JsonSerializerOptions DescriptorOptions = new(JsonSerializerDefaults.Web)
    {
        AllowOutOfOrderMetadataProperties = true
    };

    public async Task<ActivityAuthoringCatalogView> ListAsync(ListActivityAuthoringCatalog request, CancellationToken cancellationToken)
    {
        var definitions = await definitionStore.ListAsync(new ActivityDefinitionFilter(), cancellationToken);
        var definitionsById = definitions.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var versions = await versionStore.ListAsync(cancellationToken);
        var settings = await settingsStore.LoadAsync(ActivityAvailabilitySettings.HostDefaultScope, cancellationToken);
        var addableKeys = availabilityEvaluator.FilterAddable(definitions, settings)
            .Select(x => x.ActivityTypeKey)
            .ToHashSet(StringComparer.Ordinal);
        var registry = activityRegistry is null ? null : new ActivityRegistry(activityRegistry.All);

        var persistedItems = versions
            .Where(version => definitionsById.ContainsKey(version.DefinitionId))
            .Select(version => (Version: version, Definition: definitionsById[version.DefinitionId]))
            .Select(item => (item.Version, item.Definition, RuntimeRefusal: RuntimeRefusal(item.Definition.ActivityTypeKey,
                item.Version.Version, item.Version.ConsumerKey)))
            .Where(item => request.Availability == ActivityCatalogAvailability.All ||
                (item.RuntimeRefusal is null && addableKeys.Contains(item.Definition.ActivityTypeKey)))
            .OrderBy(item => item.Definition.Category, StringComparer.Ordinal)
            .ThenBy(item => item.Definition.DisplayName, StringComparer.Ordinal)
            .ThenBy(item => item.Version.Id, StringComparer.Ordinal)
            .ToArray();

        var persisted = new List<ActivityAuthoringDescriptorView>(persistedItems.Length);
        foreach (var item in persistedItems)
        {
            // Feature attribution is only meaningful for CLR-backed versions: their activity type key is
            // a well-known type alias that resolves to the providing feature's assembly. Other consumers
            // (e.g. graph activities) keep source provenance but carry no feature id.
            var featureId = string.Equals(item.Version.ConsumerKey, ActivityProvenanceConstants.ClrActivityConsumerKey, StringComparison.Ordinal)
                ? await featureAttributionResolver.ResolveProvidingFeatureAsync(item.Definition.ActivityTypeKey, cancellationToken)
                : null;
            var clrType = ResolveClrType(item.Definition.ActivityTypeKey);
            var available = item.RuntimeRefusal is null && addableKeys.Contains(item.Definition.ActivityTypeKey);
            var registration = registry?.Find(item.Definition.ActivityTypeKey, item.Version.Version);
            var result = registration?.Descriptor.Result is { } registeredResult
                ? new ActivityTypeReferenceView(registeredResult.Type, registeredResult.CollectionKind ?? CollectionKind.Single.ToString())
                : ResolveResultType(clrType);
            persisted.Add(ToView(item.Version, item.Definition, available, featureId,
                ReadExecutionType(item.Version, registration?.Descriptor.IsTrigger),
                clrType is null ? null : ActivityTypeMetadata.GetDeclaredActivityType(clrType),
                item.RuntimeRefusal ?? availability?.Value.ExclusionReason(item.Definition.ActivityTypeKey)) with { Result = result });
        }

        // Built-in engine intrinsics (Set Variable, Set Output, …) are code-owned and always addable: they
        // have no persisted catalog row and are never gated by the availability policy.
        var builtIns = builtInDescriptorProviders
            .SelectMany(provider => provider.GetDescriptors())
            .OrderBy(descriptor => descriptor.Category, StringComparer.Ordinal)
            .ThenBy(descriptor => descriptor.DisplayName, StringComparer.Ordinal);

        return new ActivityAuthoringCatalogView(persisted.Concat(builtIns).ToArray());

        string? RuntimeRefusal(string type, string version, string? consumer)
        {
            if (registry is null || consumer == WellKnownRuntimeActivityConsumers.GraphActivity)
                return null;

            return registry.Find(type, version) is { } registered
                ? registered.Unavailable
                : $"Install a compatible registration for {type} at pinned version {version}.";
        }
    }

    // Legacy hosts can still expose reflective result metadata for their installed CLR catalog rows.
    private Type? ResolveClrType(string activityTypeKey) =>
        wellKnownTypeRegistry is not null && wellKnownTypeRegistry.TryGetTypeOrDefault(activityTypeKey, out var clrType) && clrType != typeof(object)
            ? clrType
            : null;

    // The type publication pins for `$result` (ExecutableNodeCompiler): the single IActivityResult<TResult> argument,
    // aliased by TypeAliasConvention. Clients type a value read from the whole result with it.
    private static ActivityTypeReferenceView? ResolveResultType(Type? clrType)
    {
        if (clrType is null || ActivityTypeMetadata.GetAtomicResultType(clrType) is not { } resultType)
            return null;
        var reference = TypeReferenceFactory.FromClrType(resultType, TypeAliasConvention.CanonicalAlias);
        return new ActivityTypeReferenceView(reference.Alias, reference.CollectionKind.ToString());
    }

    private static ActivityAuthoringDescriptorView ToView(
        Persistence.Core.Entities.ActivityDefinitionVersion version,
        Persistence.Core.Entities.ActivityDefinition definition,
        bool available,
        string? featureId,
        string executionType,
        string? runtimeActivityType,
        string? exclusionReason)
    {
        if (!ActivityStructureDesignFacetReader.TryReadSingle(version.DesignFacets, out var structureFacet))
            throw new InvalidOperationException(
                $"Activity definition version '{version.Id}' declares more than one structure design facet.");
        var structure = structureFacet is null
            ? null
            : new ActivityAuthoringStructureView(structureFacet.Kind, structureFacet.SchemaVersion, structureFacet.Payload.Clone());
        var paletteHints = version.DesignFacets.FirstOrDefault(facet => facet.Kind == "elsa.activity-palette" && facet.SchemaVersion == "1")?.Payload;
        var displayName = paletteHints is { ValueKind: JsonValueKind.Object } hints &&
                          hints.TryGetProperty("displayName", out var label) && label.ValueKind == JsonValueKind.String
            ? label.GetString()
            : null;

        return new ActivityAuthoringDescriptorView(
            version.Id,
            definition.ActivityTypeKey,
            version.Version,
            string.IsNullOrWhiteSpace(displayName) ? definition.DisplayName ?? definition.ActivityTypeKey : displayName,
            definition.Category,
            definition.Description,
            executionType,
            available,
            available ? null : exclusionReason ?? "Excluded by the effective activity availability policy.",
            version.Inputs.Select(ToView).ToArray(),
            version.Outputs.Select(ToView).ToArray(),
            version.DesignFacets.SelectMany(ToPorts).ToArray(),
            structureFacet?.Payload.Clone(),
            new ActivityAuthoringTemplateView(
                "activity",
                version.Id,
                new Dictionary<string, ActivityArgumentValue>(StringComparer.Ordinal),
                new Dictionary<string, ActivityArgumentValue>(StringComparer.Ordinal),
                structure),
            Provenance: new ActivityAuthoringProvenanceView(version.SourceKind, version.SourceId, featureId),
            IconName: ActivityIconName.ReadFromFacets(version.DesignFacets))
        {
            DesignFacets = version.DesignFacets.Select(facet => new ActivityDesignFacet(facet.Kind, facet.SchemaVersion, facet.Payload.Clone())).ToArray(),
            PaletteHints = paletteHints?.Clone(),
            RuntimeActivityType = runtimeActivityType,
            AccessesUndeclaredVariables = VariableAccessDesignFacet.AccessesUndeclaredVariables(version.DesignFacets)
        };
    }

    private string ReadExecutionType(Persistence.Core.Entities.ActivityDefinitionVersion version, bool? isRegisteredTrigger)
    {
        var stored = version.ExecutionType.ToString();
        if (isRegisteredTrigger is { } isTrigger)
            return isTrigger
                ? ActivityExecutionType.Trigger.ToString()
                : version.ExecutionType == ActivityExecutionType.Trigger ? ActivityExecutionType.Action.ToString() : stored;

        if (wellKnownTypeRegistry is null || version.ConsumerKey != ActivityProvenanceConstants.ClrActivityConsumerKey ||
            version.DescriptorPayload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return stored;

        ClrActivityDescriptor? descriptor;
        try
        {
            // Match publication's CLR descriptor semantics; the definition type key is not the descriptor alias.
            descriptor = version.DescriptorPayload.Deserialize<ClrActivityDescriptor>(DescriptorOptions);
        }
        catch (JsonException)
        {
            return stored;
        }

        return descriptor is not null && !string.IsNullOrWhiteSpace(descriptor.TypeAlias) &&
               ResolveClrType(descriptor.TypeAlias) is { } type && ActivityTypeMetadata.IsTrigger(type)
            ? ActivityExecutionType.Trigger.ToString()
            : stored;
    }

    private static ActivityInputDescriptorView ToView(InputDefinition input) =>
        new(
            input.ReferenceKey,
            input.Name,
            input.Type.Alias,
            input.Type.CollectionKind,
            input.DisplayName,
            input.Description,
            input.Order,
            input.Category,
            input.IsBrowsable ?? true,
            input.IsRequired,
            input.IsNullable,
            input.UiHint,
            input.DefaultValue,
            input.DefaultSyntax,
            input.UISpecifications,
            IsSensitive: input.IsSensitive == true || input.IsCredential == true,
            IsCredential: input.IsCredential == true,
            Tier: ActivityInputTiers.NormalizeOrNull(input.Tier),
            ConnectionType: string.IsNullOrWhiteSpace(input.ConnectionType) ? null : input.ConnectionType,
            VariableAccess: string.IsNullOrWhiteSpace(input.VariableAccess) ? null : input.VariableAccess);

    private static ActivityOutputDescriptorView ToView(OutputDefinition output) =>
        new(
            output.Name,
            output.Type.Alias,
            output.Type.CollectionKind,
            output.DisplayName,
            output.Description,
            output.Category,
            output.IsBrowsable ?? true)
        {
            ReferenceKey = output.ReferenceKey
        };

    private static IEnumerable<ActivityPortDescriptorView> ToPorts(ActivityDesignFacet facet)
    {
        if (facet.Payload.ValueKind != JsonValueKind.Object ||
            !facet.Payload.TryGetProperty("ports", out var ports) ||
            ports.ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var port in ports.EnumerateArray())
        {
            if (port.ValueKind != JsonValueKind.Object ||
                !port.TryGetProperty("name", out var nameProperty) ||
                string.IsNullOrWhiteSpace(nameProperty.GetString()))
                continue;

            var name = nameProperty.GetString()!;
            yield return new ActivityPortDescriptorView(
                name,
                ReadString(port, "displayName") ?? name,
                ReadString(port, "type"),
                ReadBoolean(port, "isBrowsable") ?? true,
                ReadString(port, "referenceKey") ?? name);
        }
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static bool? ReadBoolean(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? property.GetBoolean()
            : null;
}

/// <summary>The authoring catalog seam.</summary>
public interface IActivityAuthoringCatalogReader
{
    Task<ActivityAuthoringCatalogView> ListAsync(ListActivityAuthoringCatalog request, CancellationToken cancellationToken);
}
