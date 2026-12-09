using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Primitives.Models;

namespace Elsa.Activities.Design.Reconciliation.Clr.Services;

/// <summary>Projects a registry descriptor into the durable authoring catalog.</summary>
internal static class RegisteredActivityCatalogModel
{
    private const string Provider = "elsa.activity-registry";
    private const string SchemaVersion = "1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ActivityVersionReconciliationModel From(ActivityDescriptor descriptor) => new(
        Id: null, descriptor.Version, descriptor.Type, descriptor.Presentation.Name, descriptor.Presentation.Category,
        descriptor.Presentation.Description, Provider, SchemaVersion, Provider, SchemaVersion, descriptor,
        descriptor.Inputs.Select(Input), descriptor.Outputs.Select(Output), Facets(descriptor),
        descriptor.IsTrigger ? ActivityExecutionType.Trigger : ActivityExecutionType.Action);

    private static InputDefinition Input(ActivityInputDescriptor input)
    {
        JsonElement? ui = input.OptionsProvider is { } provider
            ? JsonSerializer.SerializeToElement(new { optionsProvider = new { key = provider, dependsOn = input.OptionsProviderDependencies } }, Json)
            : input.Options.Count == 0 ? null : JsonSerializer.SerializeToElement(new { options = input.Options }, Json);
        return new(input.Key, input.Key, Type(input.Type, input.CollectionKind), null, input.DisplayName ?? input.Key,
            input.Category, input.IsNullable, Description: input.Description, Order: input.Order, UiHint: input.UIHint,
            UISpecifications: ui, IsRequired: input.Required, DefaultValue: input.DefaultValue, DefaultSyntax: input.DefaultSyntax,
            IsSensitive: input.IsSensitive || input.IsCredential ? true : null, IsCredential: input.IsCredential ? true : null,
            Tier: input.Tier?.ToString().ToLowerInvariant(), ConnectionType: input.ConnectionType);
    }

    private static OutputDefinition Output(ActivityOutputDescriptor output) => new(
        output.Key, output.Key, Type(output.Type, output.CollectionKind), null, output.DisplayName ?? output.Key,
        null, output.IsNullable, Description: output.Description, IsRequired: output.IsRequired, SourceRepresentation: output.SourceRepresentation);

    private static TypeReference Type(string alias, string? shape) =>
        new(alias, shape is null ? CollectionKind.Single : Enum.Parse<CollectionKind>(shape, ignoreCase: true));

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

        var ports = descriptor.Outcomes.Select(name => new { name, type = "outcome" }).ToArray();
        if (descriptor.ValueOutcomes is { } values)
            yield return Facet("elsa.outcomes", SchemaVersion, new
            {
                ports,
                dynamicOutcomes = new { kind = "valuePerItem", source = values.InputKey, unmatched = values.UnmatchedOutcome ?? "Unmatched" }
            });
        else if (ports.Length > 0)
            yield return Facet("elsa.outcomes", SchemaVersion, new { ports });
    }

    private static ActivityDesignFacet Facet<T>(string kind, string version, T payload) =>
        new(kind, version, JsonSerializer.SerializeToElement(payload, Json));
}
