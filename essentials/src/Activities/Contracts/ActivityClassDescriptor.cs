using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Elsa.Primitives.Extensions;
using Elsa.Primitives.Models;
using Elsa.Primitives.Versioning;

namespace Elsa.Activities;

internal static class ActivityClassDescriptor
{
    private const BindingFlags InstanceProperties = BindingFlags.Public | BindingFlags.Instance;

    public static ActivityDescriptor Describe(Type type)
    {
        if (type.IsAbstract)
            throw new InvalidOperationException($"Activity class '{type.FullName}' must be concrete.");
        var declaration = type.GetCustomAttribute<ActivityAttribute>(inherit: false) ??
            throw new InvalidOperationException($"Activity class '{type.FullName}' must declare an activity key.");
        var version = ReadVersion(type);
        var result = ResultType(type);
        var inputs = DeclaredInputs(type).Select(input => ReadInput(type, input.Member, input.Attribute)).ToArray();
        var outputs = result?.GetProperties(InstanceProperties).Select(ReadOutput).OfType<ActivityOutputDescriptor>().ToArray() ?? [];
        var outcomes = type.GetCustomAttributes<ActivityOutcomeAttribute>().Select(outcome => outcome.Key).ToArray();
        var slots = type.GetCustomAttributes<ActivityChildSlotAttribute>().Select(ReadSlot).ToArray();
        var structure = type.GetCustomAttribute<ActivityStructureAttribute>();
        var valueOutcomes = type.GetCustomAttribute<ActivityValueOutcomesAttribute>();
        var palette = type.GetCustomAttribute<ActivityPaletteAttribute>();
        var background = type.GetCustomAttribute<BackgroundAttribute>();
        var caseOutcomes = type.GetCustomAttribute<ActivityCaseOutcomesAttribute>();

        return new ActivityDescriptor(declaration.Type, version, Kind(type), inputs, outputs, outcomes, slots,
            structure is null ? null : new(structure.Kind, structure.SchemaVersion, structure.Mode, structure.SupportsScopedVariables),
            type.IsDefined(typeof(TriggerActivityAttribute)),
            type.GetCustomAttribute<ActivitySideEffectProfileAttribute>()?.Profile ?? SideEffectProfile.External,
            type.IsDefined(typeof(EffectFreeAttribute)), type.IsDefined(typeof(WaitsOnTimerOnlyAttribute)),
            background is null ? null : new(TimeoutInputKey(type, background.TimeoutInput), background.DefaultTimeoutMilliseconds, background.TimeoutOutcome),
            new ActivityPresentation(DisplayName(type), Category(type), type.GetCustomAttribute<DescriptionAttribute>()?.Description, declaration.Icon)
            {
                IsDiscoverable = declaration.IsDiscoverable,
                Palette = palette is null ? null : new(palette.ContainerModes, palette.SlotIds, palette.AncestorActivityTypes,
                    palette.ResourceKinds, palette.Description)
            })
        {
            Result = result is null ? null : ResultDescriptor(result),
            ValueOutcomes = valueOutcomes is null ? null : new(valueOutcomes.InputKey, valueOutcomes.UnmatchedOutcome)
            {
                SelectsOnEveryCompletion = valueOutcomes.SelectsOnEveryCompletion
            },
            CaseOutcomes = caseOutcomes is null ? null : new(caseOutcomes.SlotName, caseOutcomes.ModeProperty, caseOutcomes.EveryMatchMode),
            ScriptInput = type.GetCustomAttribute<ActivityScriptOutcomesAttribute>()?.ScriptInputKey,
            AccessesWorkflowState = declaration.AccessesWorkflowState
        };
    }

    private static string DisplayName(Type type) =>
        type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName is { } name && !string.IsNullOrWhiteSpace(name) ? name.Trim() : type.Name.Humanize();

    // Without a declared category, the last segment of the assembly name groups the module's activities.
    private static string? Category(Type type) =>
        type.GetCustomAttribute<CategoryAttribute>()?.Category is { } category && !string.IsNullOrWhiteSpace(category)
            ? category
            : type.Assembly.GetName().Name?.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Humanize();

    private static string? TimeoutInputKey(Type type, string? name) =>
        name is not null && type.GetProperty(name, InstanceProperties)?.GetCustomAttribute<ActivityInputAttribute>() is { } input
            ? input.Key ?? name
            : name;

    private static ActivityKind Kind(Type type)
    {
        if (typeof(CompositeActivity).IsAssignableFrom(type))
            return ActivityKind.Composite;
        if (typeof(IStatefulActivity).IsAssignableFrom(type))
            return ActivityKind.Waiting;
        if (typeof(IActivity).IsAssignableFrom(type))
            return ActivityKind.Leaf;

        throw new InvalidOperationException($"Activity class '{type.FullName}' has no activity callback contract.");
    }

    internal static string ReadVersion(Type type)
    {
        if (type.GetCustomAttribute<VersionAttribute>() is { } declared)
        {
            if (SemVer.TryParse(declared.Version, out _))
                return declared.Version;
            throw new InvalidOperationException($"Activity class '{type.FullName}' declares invalid version '{declared.Version}'.");
        }

        var informational = type.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is not null && SemVer.TryParse(informational, out _))
            return informational;
        if (type.Assembly.GetName().Version is { } version)
            return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";

        throw new InvalidOperationException($"Activity class '{type.FullName}' has no semantic version.");
    }

    private static Type? ResultType(Type type)
    {
        for (var candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            if (!candidate.IsGenericType)
                continue;

            var definition = candidate.GetGenericTypeDefinition();
            if (definition == typeof(Activity<>) || definition == typeof(StatefulActivity<,,>))
                return candidate.GetGenericArguments()[0];
        }

        return null;
    }

    internal static IReadOnlyCollection<Type> ValueTypes(Type type)
    {
        var types = DeclaredInputs(type).Select(input => input.Member.PropertyType).ToHashSet();
        if (ResultType(type) is not { } result)
            return types;
        types.Add(result);
        types.UnionWith(result.GetProperties(InstanceProperties)
            .Where(property => property.IsDefined(typeof(OutputAttribute)))
            .Select(property => property.PropertyType));
        return types;
    }

    internal static IEnumerable<(PropertyInfo Member, ActivityInputAttribute Attribute)> DeclaredInputs(Type type)
    {
        foreach (var member in type.GetProperties(InstanceProperties))
            if (member.GetCustomAttribute<ActivityInputAttribute>() is { } input)
                yield return (member, input);
    }

    private static ActivityInputDescriptor ReadInput(Type activity, PropertyInfo property, ActivityInputAttribute input)
    {
        var key = input.Key ?? property.Name;
        var type = property.PropertyType;
        var connection = property.GetCustomAttribute<ActivityConnectionAttribute>()?.ConnectionType;
        var refusal = activity.GetCustomAttributes<RefusesSecretBindingAttribute>()
            .SingleOrDefault(attribute => StringComparer.Ordinal.Equals(attribute.InputKey, key));
        if (input.IsCredential && (type != typeof(string) || !string.IsNullOrWhiteSpace(input.DefaultValue) || refusal is not null))
            throw new InvalidOperationException($"Activity '{activity.FullName}' declares credential input '{key}' which cannot accept a secret binding.");

        var reference = TypeReferenceFactory.FromClrType(type, TypeAliasConvention.CanonicalAlias);
        return new ActivityInputDescriptor(key, reference.Alias, property.IsDefined(typeof(RequiredAttribute)),
            input.IsSensitive || input.IsCredential, input.IsCredential, input.WorkflowReference, connection)
        {
            CollectionKind = reference.CollectionKind.ToString(),
            Element = reference.Element,
            IsNullable = new NullabilityInfoContext().Create(property).WriteState == NullabilityState.Nullable,
            OmitNullLiteral = input.OmitNullLiteral,
            SecretBindingRefusal = refusal?.Reason,
            DisplayName = input.DisplayName ?? property.Name.Humanize(),
            Description = input.Description,
            Category = input.Category,
            Order = input.Order,
            Tier = Enum.IsDefined(input.Tier) ? input.Tier : null,
            DefaultValue = ReadDefault(type, input.DefaultValue),
            DefaultSyntax = input.DefaultSyntax ?? (connection is null ? null : "Connection"),
            UIHint = input.UIHint ?? (connection is null ? null : "connection-picker"),
            Options = ReadOptions(property, input),
            OptionsProvider = input.OptionsProvider,
            OptionsProviderDependencies = input.OptionsProviderDependencies ?? []
        };
    }

    private static JsonElement? ReadDefault(Type type, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (type == typeof(string))
            return JsonSerializer.SerializeToElement(value);

        try
        {
            using var document = JsonDocument.Parse(value);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Not JSON, so the text of a scalar such as an enum name or a time span.
            return JsonSerializer.SerializeToElement(value);
        }
    }

    private static ActivityInputOptionDescriptor[] ReadOptions(PropertyInfo property, ActivityInputAttribute input) =>
        (input.Options ?? []).Select(option => new ActivityInputOptionDescriptor(option, JsonSerializer.SerializeToElement(option)))
            .Concat(property.GetCustomAttributes<ActivityInputOptionAttribute>().Select(option =>
                new ActivityInputOptionDescriptor(option.Label, OptionValue(option.Value))))
            .ToArray();

    // An enum input binds by member name, as an authored literal spells it.
    private static JsonElement OptionValue(object value) =>
        JsonSerializer.SerializeToElement(value is Enum member ? member.ToString() : value);

    private static ActivityOutputDescriptor? ReadOutput(PropertyInfo property)
    {
        if (property.GetCustomAttribute<OutputAttribute>() is not { } output)
            return null;

        var reference = TypeReferenceFactory.FromClrType(property.PropertyType, TypeAliasConvention.CanonicalAlias);
        return new ActivityOutputDescriptor(output.Key ?? property.Name, reference.Alias,
            output.Path ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name), output.IsRequired, output.HasSourceRepresentation ? output.SourceRepresentation : null)
        {
            CollectionKind = reference.CollectionKind.ToString(),
            Element = reference.Element,
            IsNullable = new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable,
            DisplayName = output.DisplayName ?? property.Name.Humanize(),
            Description = output.Description
        };
    }

    private static ActivityResultDescriptor ResultDescriptor(Type type)
    {
        var reference = TypeReferenceFactory.FromClrType(type, TypeAliasConvention.CanonicalAlias);
        return new(reference.Alias, reference.CollectionKind.ToString()) { Element = reference.Element };
    }

    private static ActivitySlotDescriptor ReadSlot(ActivityChildSlotAttribute slot) =>
        new(slot.Name, slot.Cardinality, slot.Property, slot.DisplayName)
        {
            CollectionProperty = slot.CollectionProperty,
            ChildProperty = slot.ChildProperty,
            LabelProperty = slot.LabelProperty,
            SlotNameTemplate = slot.SlotNameTemplate,
            ItemIdProperty = slot.ItemIdProperty,
            ConditionProperty = slot.ConditionProperty
        };
}
