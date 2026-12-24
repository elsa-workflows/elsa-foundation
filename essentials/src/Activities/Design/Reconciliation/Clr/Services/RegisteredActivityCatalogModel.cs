using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Primitives.Models;

namespace Elsa.Activities.Design.Reconciliation.Clr.Services;

/// <summary>Projects a registry descriptor into the durable authoring catalog.</summary>
internal static class RegisteredActivityCatalogModel
{
    private const string Provider = ActivityRegistry.CatalogConsumer;
    public const string SchemaVersion = "1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ActivityVersionReconciliationModel From(ActivityDescriptor descriptor, ActivityVersionReconciliationModel? legacy = null)
    {
        var facets = Facets(descriptor).ToArray();
        if (legacy is null)
            return new(Id: null, descriptor.Version, descriptor.Type, descriptor.Presentation.Name, descriptor.Presentation.Category,
                descriptor.Presentation.Description, Provider, SchemaVersion, Provider, SchemaVersion, descriptor,
                descriptor.Inputs.Select(Input), descriptor.Outputs.Select(Output), facets,
                descriptor.IsTrigger ? ActivityExecutionType.Trigger : ActivityExecutionType.Action);

        // The registration supplies the member inventory and structure. Retain the CLR carrier types and
        // outcome facets, which carry nested collection and script details the transitional descriptor cannot express.
        var inputs = legacy.Inputs.ToDictionary(input => input.ReferenceKey, StringComparer.Ordinal);
        var outputs = legacy.Outputs.ToDictionary(output => output.ReferenceKey, StringComparer.Ordinal);
        var contractFacets = facets.Where(facet => facet.Kind == descriptor.Structure?.Kind).ToArray();
        var otherFacets = legacy.DesignFacets.Where(facet => !ActivityStructureDesignFacetReader.TryReadContract(facet, out _) &&
            facet.Kind != ClrAssemblyScanner.ReplacedActivityTypesFacetKind);
        return legacy with
        {
            Version = descriptor.Version,
            ActivityTypeKey = descriptor.Type,
            Inputs = descriptor.Inputs.Select(input => inputs.TryGetValue(input.Key, out var existing)
                ? existing with
                {
                    IsNullable = input.IsNullable, IsRequired = input.Required,
                    IsSensitive = input.IsSensitive || input.IsCredential ? true : null, IsCredential = input.IsCredential ? true : null,
                    ConnectionType = input.ConnectionType
                }
                : Input(input)).ToArray(),
            Outputs = descriptor.Outputs.Select(output => outputs.TryGetValue(output.Key, out var existing)
                ? existing with
                {
                    IsNullable = output.IsNullable, IsRequired = output.IsRequired,
                    SourceRepresentation = output.SourceRepresentation
                }
                : Output(output)).ToArray(),
            DesignFacets = [.. otherFacets, .. contractFacets]
        };
    }

    private static InputDefinition Input(ActivityInputDescriptor input)
    {
        JsonElement? ui = input.OptionsProvider is { } provider
            ? JsonSerializer.SerializeToElement(new { optionsProvider = new { key = provider, dependsOn = input.OptionsProviderDependencies } }, Json)
            : input.Options.Count == 0 ? null : JsonSerializer.SerializeToElement(new { options = input.Options }, Json);
        return new(input.Key, input.Key, Type(input.Type, input.CollectionKind, input.Element), null, input.DisplayName ?? input.Key,
            input.Category, input.IsNullable, Description: input.Description, Order: input.Order, UiHint: input.UIHint,
            UISpecifications: ui, IsRequired: input.Required, DefaultValue: input.DefaultValue, DefaultSyntax: input.DefaultSyntax,
            IsSensitive: input.IsSensitive || input.IsCredential ? true : null, IsCredential: input.IsCredential ? true : null,
            Tier: input.Tier?.ToString().ToLowerInvariant(), ConnectionType: input.ConnectionType);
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
                structure.Mode, structure.SupportsScopedVariables, slots, ClrAssemblyScanner.BuildInitialPayload(structure.Mode, slots)));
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
        new(kind, version, JsonSerializer.SerializeToElement(payload, Json));
}
