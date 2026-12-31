using System.Reflection;
using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;

namespace Elsa.Activities.Design.Reconciliation.Clr.Services;

/// <summary>Projects a registry descriptor into the durable authoring catalog.</summary>
internal static class RegisteredActivityCatalogModel
{
    private const string Provider = ActivityRegistry.CatalogConsumer;
    public const string SchemaVersion = "1";

    public static ActivityVersionReconciliationModel From(ActivityRegistration registration)
    {
        var descriptor = registration.Descriptor;
        return new(Id: null, CatalogVersion(descriptor), descriptor.Type, descriptor.Presentation.Name, descriptor.Presentation.Category,
            descriptor.Presentation.Description, Provider, SchemaVersion, Provider, SchemaVersion, Contract(descriptor),
            descriptor.Inputs.Select(Input), descriptor.Outputs.Select(Output), [.. Facets(descriptor), BuildFacet(registration)],
            descriptor.IsTrigger ? ActivityExecutionType.Trigger : ActivityExecutionType.Action);
    }

    /// <summary>The version of the catalog row, without build metadata: builds that differ only in that are one version.</summary>
    public static string CatalogVersion(ActivityDescriptor descriptor) => WithoutBuildMetadata(descriptor.Version);

    /// <summary>
    /// What a published workflow uses of the descriptor. Labels, hints and options are only in the inputs, outputs and facets
    /// of the row, where they can change.
    /// </summary>
    private static ActivityDescriptor Contract(ActivityDescriptor descriptor) => descriptor with
    {
        Version = CatalogVersion(descriptor),
        Presentation = new(descriptor.Type),
        Slots = [.. descriptor.Slots.Select(slot => slot with { DisplayName = slot.Key })],
        Outputs = [.. descriptor.Outputs.Select(output => output with { DisplayName = null, Description = null })],
        Inputs = [.. descriptor.Inputs.Select(input => input with
        {
            DisplayName = null,
            Description = null,
            Category = null,
            Order = 0,
            Tier = null,
            CredentialKeys = null,
            UIHint = null,
            Options = [],
            OptionsProvider = null,
            OptionsProviderDependencies = []
        })]
    };

    /// <summary>An activity is described by its class or source, then by Elsa.Activities.Core, which reads the class, and by this mapping.</summary>
    private static ActivityDesignFacet BuildFacet(ActivityRegistration registration) => ActivityVersionPresentation.BuildFacet(
        new[] { registration.ProvidedBy?.Assembly, typeof(ActivityDescriptor).Assembly, typeof(RegisteredActivityCatalogModel).Assembly }
            .OfType<Assembly>().Select(VersionAttribute.Of).OfType<string>().Select(WithoutBuildMetadata));

    private static string WithoutBuildMetadata(string version) => version.Split('+')[0];

    private static InputDefinition Input(ActivityInputDescriptor input)
    {
        JsonElement? ui = input.OptionsProvider is { } provider
            ? JsonSerializer.SerializeToElement(new { optionsProvider = new { key = provider, dependsOn = input.OptionsProviderDependencies } }, JsonBaseline.Options)
            : input.Options.Count == 0 ? null : JsonSerializer.SerializeToElement(new { options = input.Options }, JsonBaseline.Options);
        return new(input.Key, input.Key, Type(input.Type, input.CollectionKind, input.Element), null, input.DisplayName ?? input.Key,
            input.Category, input.IsNullable, Description: input.Description, Order: input.Order, UiHint: input.UIHint ?? (input.ConnectionType is null ? null : "connection-picker"),
            UISpecifications: ui, IsRequired: input.Required, DefaultValue: input.DefaultValue, DefaultSyntax: input.DefaultSyntax,
            IsSensitive: input.IsSensitive || input.IsCredential ? true : null, IsCredential: input.IsCredential ? true : null,
            Tier: input.Tier?.ToString().ToLowerInvariant(), ConnectionType: input.ConnectionType)
        {
            CredentialKeys = input.CredentialKeys
        };
    }

    private static OutputDefinition Output(ActivityOutputDescriptor output) => new(
        output.Key, output.Key, Type(output.Type, output.CollectionKind, output.Element), null, output.DisplayName ?? output.Key,
        null, output.IsNullable, Description: output.Description, IsRequired: output.IsRequired, SourceRepresentation: output.SourceRepresentation);

    private static TypeReference Type(string alias, string? shape, TypeReference? element) =>
        new(alias, shape is null ? CollectionKind.Single : Enum.Parse<CollectionKind>(shape, ignoreCase: true), element);

    private static IEnumerable<ActivityDesignFacet> Facets(ActivityDescriptor descriptor)
    {
        if (descriptor.Structure is { } structure)
        {
            var slots = descriptor.Slots.Select(slot => new ActivityChildSlotDesignDescriptor(slot.Key, slot.Property,
                slot.DisplayName, slot.Cardinality, slot.CollectionProperty, slot.ChildProperty, slot.LabelProperty, slot.SlotNameTemplate)
            {
                ItemIdProperty = slot.ItemIdProperty,
                ConditionProperty = slot.ConditionProperty
            }).ToArray();
            yield return Facet(structure.Kind, structure.SchemaVersion, new ActivityStructureDesignFacetPayload(
                structure.Mode, structure.SupportsScopedVariables, slots, InitialPayload(structure.Mode, slots)));
        }
        if (descriptor.Presentation.Palette is { } palette)
            yield return Facet("elsa.activity-palette", SchemaVersion, palette);
        if (ActivityIconName.ToFacet(descriptor.Presentation.Icon) is { } icon)
            yield return icon;
        if (descriptor.ScriptInput is not null)
            yield return Facet(VariableAccessDesignFacet.Kind, VariableAccessDesignFacet.SchemaVersion,
                new Dictionary<string, bool> { [VariableAccessDesignFacet.AccessesUndeclaredVariablesMember] = true });
        if (descriptor.AccessesWorkflowState || descriptor.ScriptInput is not null)
            yield return Facet(WorkflowStateDesignFacet.Kind, WorkflowStateDesignFacet.SchemaVersion, new { declared = descriptor.AccessesWorkflowState });
        if (Outcomes(descriptor) is { } outcomes)
            yield return Facet("elsa.outcomes", SchemaVersion, outcomes);
        if (descriptor.ReplacedTypes is { } typeNames)
            yield return Facet("elsa.replaced-activity-types", SchemaVersion, new { typeNames });
    }

    private static IReadOnlyDictionary<string, object?> InitialPayload(
        string mode,
        IReadOnlyCollection<ActivityChildSlotDesignDescriptor> slots)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var slot in slots)
        {
            var property = slot.CollectionProperty ?? slot.Property;
            if (payload.ContainsKey(property))
                continue;

            payload[property] = slot.CollectionProperty is not null || slot.Cardinality == ActivityChildSlotCardinalities.Many
                ? Array.Empty<object>()
                : null;
        }

        if (mode == "flowchart")
        {
            payload.TryAdd("connections", Array.Empty<object>());
            payload.TryAdd("startNodeId", null);
            payload.TryAdd("nodeMetadata", new Dictionary<string, object>(StringComparer.Ordinal));
            payload.TryAdd("connectionMetadata", new Dictionary<string, object>(StringComparer.Ordinal));
        }

        return payload;
    }

    private static Dictionary<string, object>? Outcomes(ActivityDescriptor descriptor)
    {
        var dynamicOutcomes = DynamicOutcomes(descriptor);
        if (descriptor.Outcomes.Count == 0 && dynamicOutcomes is null && descriptor.ScriptInput is null)
            return null;

        var outcomes = new Dictionary<string, object> { ["ports"] = descriptor.Outcomes.Select(name => new { name, type = "outcome" }).ToArray() };
        if (dynamicOutcomes is not null)
            outcomes["dynamicOutcomes"] = dynamicOutcomes;
        if (descriptor.ScriptInput is { } script)
            outcomes["scriptInput"] = script;
        return outcomes;
    }

    private static Dictionary<string, object>? DynamicOutcomes(ActivityDescriptor descriptor)
    {
        if (descriptor.ValueOutcomes is { } values)
        {
            var perItem = new Dictionary<string, object>
            {
                ["kind"] = "valuePerItem", ["source"] = values.InputKey, ["selectsOnEveryCompletion"] = values.SelectsOnEveryCompletion
            };
            if (values.UnmatchedOutcome is { } unmatched)
                perItem["unmatched"] = unmatched;
            return perItem;
        }

        if (descriptor.CaseOutcomes is not { } cases)
            return null;
        var perCase = new Dictionary<string, object> { ["kind"] = "labelPerCase", ["slot"] = cases.Slot };
        if (cases is { ModeProperty: { } mode, EveryMatchMode: { } everyMatch })
        {
            perCase["modeProperty"] = mode;
            perCase["everyMatchMode"] = everyMatch;
        }
        return perCase;
    }

    private static ActivityDesignFacet Facet<T>(string kind, string version, T payload) =>
        new(kind, version, JsonSerializer.SerializeToElement(payload, JsonBaseline.Options));
}
