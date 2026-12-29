using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Primitives.Extensions;
using Elsa.Primitives.Models;

namespace Elsa.Activities;

internal static class ActivityClassDescriptor
{
    private const BindingFlags InstanceProperties = BindingFlags.Public | BindingFlags.Instance;

    public static ActivityDescriptor Describe(Type type)
    {
        if (type.IsAbstract)
            throw new InvalidOperationException($"Activity class '{type.FullName}' must be concrete.");
        var declaration = type.GetCustomAttribute<ActivityAttribute>(inherit: false);
        var version = VersionAttribute.Of(type);
        var result = ResultType(type);
        var inputs = ActivityInputAttribute.InputsOf(type).Select(input => ReadInput(type, input.Property, input.Key)).ToArray();
        var outputs = DeclaredOutputs(result).Select(ReadOutput).ToArray();
        var outcomes = type.GetCustomAttributes<ActivityOutcomeAttribute>().Select(outcome => outcome.Key).ToArray();
        var slots = type.GetCustomAttributes<ActivityChildSlotAttribute>().Select(ReadSlot).ToArray();
        var structure = type.GetCustomAttribute<ActivityStructureAttribute>();
        var valueOutcomes = type.GetCustomAttribute<ActivityValueOutcomesAttribute>();
        var palette = type.GetCustomAttribute<ActivityPaletteAttribute>();
        var kind = Kind(type);
        var background = type.GetCustomAttribute<BackgroundAttribute>();
        if (background is not null && kind != ActivityKind.Leaf)
            throw new InvalidOperationException($"Activity class '{type.FullName}' declares [Background], which only an activity without children and waits can.");
        if (background is { MaxAttempts: < 1 } or { FirstRetryDelayMilliseconds: < 0 })
            throw new InvalidOperationException($"Activity class '{type.FullName}' declares [Background] with fewer than one attempt or a negative retry delay.");
        var caseOutcomes = type.GetCustomAttribute<ActivityCaseOutcomesAttribute>();
        var scriptInput = type.GetCustomAttribute<ActivityScriptOutcomesAttribute>()?.ScriptInputKey;
        foreach (var source in new[] { valueOutcomes?.InputKey, scriptInput })
            if (source is not null && inputs.All(input => input.Key != source))
                throw new InvalidOperationException($"Activity class '{type.FullName}' reads its outcomes from '{source}', which is not the key of an input.");
        var replacedTypes = type.GetCustomAttributes<ReplacesActivityTypeAttribute>(inherit: false)
            .Select(replaced => replaced.TypeName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        return new ActivityDescriptor(ActivityAttribute.KeyOf(type), version, kind, inputs, outputs, outcomes, slots,
            structure is null ? null : new(structure.Kind, structure.SchemaVersion, structure.Mode, structure.SupportsScopedVariables),
            type.IsDefined(typeof(TriggerActivityAttribute)),
            type.GetCustomAttribute<ActivitySideEffectProfileAttribute>()?.Profile ?? SideEffectProfile.External,
            type.IsDefined(typeof(EffectFreeAttribute)), type.IsDefined(typeof(WaitsOnTimerOnlyAttribute)),
            background is null ? null : new(TimeoutInputKey(type, background.TimeoutInput), background.DefaultTimeoutMilliseconds, background.TimeoutOutcome)
            {
                MaxAttempts = background.MaxAttempts, FirstRetryDelayMilliseconds = background.FirstRetryDelayMilliseconds
            },
            new ActivityPresentation(DisplayName(type), Category(type), type.GetCustomAttribute<DescriptionAttribute>()?.Description, declaration?.Icon)
            {
                IsDiscoverable = declaration?.IsDiscoverable ?? true,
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
            ScriptInput = scriptInput,
            AccessesWorkflowState = declaration?.AccessesWorkflowState ?? false,
            ReplacedTypes = replacedTypes.Length == 0 ? null : replacedTypes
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
        ActivityInputAttribute.InputsOf(type).FirstOrDefault(input => input.Property.Name == name).Key ?? name;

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

    private static Type? ResultType(Type type)
    {
        for (var candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            if (!candidate.IsGenericType)
                continue;

            var definition = candidate.GetGenericTypeDefinition();
            if (definition == typeof(Activity<>) || definition == typeof(StatefulActivity<,,>) || definition == typeof(CompositeActivity<>))
                return candidate.GetGenericArguments()[0];
        }

        // A composite without a declared result completes with an outcome only.
        return typeof(CompositeActivity).IsAssignableFrom(type) ? typeof(ActivityUnit) : null;
    }

    internal static IReadOnlyCollection<Type> ValueTypes(Type type)
    {
        var types = ActivityInputAttribute.InputsOf(type).Select(input => input.Property.PropertyType).ToHashSet();
        if (ResultType(type) is not { } result)
            return types;
        types.Add(result);
        types.UnionWith(DeclaredOutputs(result).Select(property => property.PropertyType));
        return types;
    }

    /// <summary>The public properties a caller of the type sees: one that hides another with <c>new</c> replaces it.</summary>
    internal static IEnumerable<PropertyInfo> VisibleProperties(Type type)
    {
        var properties = type.GetProperties(InstanceProperties).Where(property => property.GetIndexParameters().Length == 0).ToArray();
        return properties.Where(property => !properties.Any(other =>
            other.Name == property.Name && other.DeclaringType!.IsSubclassOf(property.DeclaringType!)));
    }

    // A result that is one value, such as text, a number, a list or a type with its own JSON form, has no outputs of its own.
    private static IEnumerable<PropertyInfo> DeclaredOutputs(Type? result)
    {
        if (result is null)
            return [];
        var isOneValue = result.IsEnum || result.Namespace is "System" || result.Namespace?.StartsWith("System.", StringComparison.Ordinal) is true ||
            typeof(IEnumerable).IsAssignableFrom(result) || result.IsDefined(typeof(JsonConverterAttribute), inherit: false);
        return VisibleProperties(result)
            .Where(property => !property.IsDefined(typeof(ActivityIgnoreAttribute)) &&
                (property.IsDefined(typeof(OutputAttribute)) || !isOneValue && IsOutputByConvention(property)));
    }

    private static bool IsOutputByConvention(PropertyInfo property) =>
        property.GetMethod is { IsPublic: true } &&
        property.GetCustomAttribute<JsonIgnoreAttribute>() is not { Condition: JsonIgnoreCondition.Always } &&
        // A path splits at dots, so it can't name such a member.
        property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name is null or { Length: > 0 } &&
        property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name.Contains('.') is not true;

    // A service or a callback is no value that a workflow can give.
    private static bool CannotHoldInput(PropertyInfo property)
    {
        var type = property.PropertyType;
        return typeof(Delegate).IsAssignableFrom(type) || typeof(Type).IsAssignableFrom(type) ||
            type == typeof(CancellationToken) ||
            type.IsInterface && !typeof(IEnumerable).IsAssignableFrom(type) && !property.IsDefined(typeof(JsonConverterAttribute)) &&
            !type.IsDefined(typeof(JsonConverterAttribute), inherit: false) && !type.IsDefined(typeof(JsonDerivedTypeAttribute), inherit: false);
    }

    private static ActivityInputDescriptor ReadInput(Type activity, PropertyInfo property, string key)
    {
        var type = property.PropertyType;
        if (CannotHoldInput(property))
            throw new InvalidOperationException($"Activity input '{activity.FullName}.{property.Name}' has type '{type.FullName}', which can't hold a workflow value. " +
                "Take a service through the constructor, make the setter private, or mark the property with [ActivityIgnore].");
        var input = property.GetCustomAttribute<ActivityInputAttribute>() ?? new();
        var connection = property.GetCustomAttribute<ActivityConnectionAttribute>()?.ConnectionType;
        var refusal = activity.GetCustomAttributes<RefusesSecretBindingAttribute>()
            .SingleOrDefault(attribute => StringComparer.Ordinal.Equals(attribute.InputKey, key));
        if (input.IsCredential && (type != typeof(string) || !string.IsNullOrWhiteSpace(input.DefaultValue) || refusal is not null))
            throw new InvalidOperationException($"Activity '{activity.FullName}' declares credential input '{key}' which cannot accept a secret binding.");

        var reference = TypeReferenceFactory.FromClrType(type, TypeAliasConvention.CanonicalAlias);
        return new ActivityInputDescriptor(key, reference.Alias, property.IsDefined(typeof(RequiredAttribute)) || property.IsDefined(typeof(RequiredMemberAttribute)),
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
            Options = ActivityInputOptions.Read(activity, property, input, () => ActivityInputAttribute.InputsOf(activity).Select(other => other.Key)),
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

    private static ActivityOutputDescriptor ReadOutput(PropertyInfo property)
    {
        var output = property.GetCustomAttribute<OutputAttribute>();
        var reference = TypeReferenceFactory.FromClrType(property.PropertyType, TypeAliasConvention.CanonicalAlias);
        return new ActivityOutputDescriptor(output?.Key ?? property.Name, reference.Alias,
            output?.Path ?? property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name),
            // Only a declared output promises its value: an activity can complete without a result.
            output?.IsRequired ?? false,
            output is { HasSourceRepresentation: true } ? output.SourceRepresentation : null)
        {
            CollectionKind = reference.CollectionKind.ToString(),
            Element = reference.Element,
            IsNullable = new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable,
            DisplayName = output?.DisplayName ?? property.Name.Humanize(),
            Description = output?.Description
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
