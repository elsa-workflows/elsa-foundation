using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Elsa.Activities.Runtime.Core;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using LegacyAttributes = Elsa.Activities.Runtime.Core.Attributes;
using LegacySideEffectProfile = Elsa.Activities.Runtime.Core.Models.SideEffectProfile;

namespace Elsa.Activities.Testing;

/// <summary>Builds complete CLR activity contracts and pinned input bindings for runtime tests.</summary>
public static class ClrActivityContractTestBuilder
{
    public static ActivityContract BuildContract(Type activityType)
    {
        ArgumentNullException.ThrowIfNull(activityType);

        var inputs = activityType.GetProperties()
            .Select(property => (Property: property, Attribute: property.GetCustomAttributes(typeof(LegacyAttributes.ActivityInputAttribute), inherit: true)
                .Cast<LegacyAttributes.ActivityInputAttribute>()
                .SingleOrDefault()))
            .Where(candidate => candidate.Attribute is not null)
            .Select(candidate =>
            {
                var attribute = candidate.Attribute!;
                var hasDefault = attribute.DefaultValue is not null;
                // Mirror ExecutableNodeCompiler: a variable-reference input pins the reference, never a value (spec 1231).
                if (VariableReferenceTypes.TryGet(candidate.Property.PropertyType, out var access, out var valueType))
                {
                    return new ActivityInputContract(
                        attribute.Key ?? candidate.Property.Name,
                        candidate.Property.Name,
                        new ValueTypeDescriptor(VariableReferenceTypes.Alias),
                        isRequired: true,
                        isNullable: false,
                        hasDefault: false,
                        defaultValue: null,
                        ActivityValuePolicy.Default)
                    {
                        VariableReference = new ActivityInputVariableReference(access, ValueType(valueType))
                    };
                }

                return new ActivityInputContract(
                    attribute.Key ?? candidate.Property.Name,
                    candidate.Property.Name,
                    ValueType(candidate.Property.PropertyType),
                    candidate.Property.IsDefined(typeof(LegacyAttributes.RequiredAttribute), inherit: true),
                    IsNullable(candidate.Property),
                    hasDefault,
                    hasDefault
                        ? JsonSerializer.SerializeToElement(ParseDefault(candidate.Property.PropertyType, attribute.DefaultValue!))
                        : null,
                    ActivityValuePolicy.Default);
            })
            .ToArray();
        var resultType = activityType.GetInterfaces()
            .Single(candidate => candidate.IsGenericType &&
                                 candidate.GetGenericTypeDefinition() == typeof(IActivityResult<>))
            .GetGenericArguments()[0];
        var projections = resultType.GetProperties()
            .Select(property => (Property: property, Attribute: property.GetCustomAttributes(typeof(LegacyAttributes.OutputAttribute), inherit: true)
                .Cast<LegacyAttributes.OutputAttribute>()
                .SingleOrDefault()))
            .Where(candidate => candidate.Attribute is not null)
            .Select(candidate => new ActivityResultProjectionContract(
                candidate.Attribute!.Key ?? candidate.Property.Name,
                candidate.Attribute.Path ?? JsonNamingPolicy.CamelCase.ConvertName(candidate.Property.Name),
                ValueType(candidate.Property.PropertyType),
                candidate.Attribute.IsRequired,
                ActivityValuePolicy.Default))
            .ToArray();
        var descriptorType = typeof(ClrActivityDescriptor).FullName!;
        var alias = TypeAliasConvention.CanonicalAlias(activityType);
        return new ActivityContract(
            activityType.FullName!,
            "1.0.0",
            descriptorType,
            JsonSerializer.SerializeToElement(new ClrActivityDescriptor(alias), Elsa.Serialization.Core.JsonBaseline.Options),
            inputs,
            new ActivityResultContract(
                ValueType(resultType),
                true,
                ActivityValuePolicy.Default,
                projections),
            activityType.GetCustomAttributes(typeof(LegacyAttributes.ActivityOutcomeAttribute), inherit: true)
                .Cast<LegacyAttributes.ActivityOutcomeAttribute>()
                .Select(attribute => attribute.Key)
                .DefaultIfEmpty(ActivityOutcomes.Done)
                .ToArray(),
            new ActivityActivationRequirement(descriptorType, alias),
            // Mirror ExecutableNodeCompiler.ResolveSideEffectProfile: unmarked ⇒ External.
            activityType.GetCustomAttribute<LegacyAttributes.ActivitySideEffectProfileAttribute>(inherit: true)?.Profile
                ?? LegacySideEffectProfile.External,
            supportsBackgroundExecution: activityType.IsDefined(typeof(LegacyAttributes.BackgroundExecutionSafeAttribute), inherit: true),
            accessesUndeclaredVariables: VariableReferenceTypes.AccessesUndeclaredVariables(activityType),
            accessesWorkflowState: LegacyAttributes.AccessesWorkflowStateAttribute.IsAccessedBy(activityType));
    }

    public static IReadOnlyDictionary<string, RuntimeInputBinding> CompleteInputBindings(
        ActivityContract contract,
        IReadOnlyDictionary<string, RuntimeInputBinding>? authoredBindings)
    {
        ArgumentNullException.ThrowIfNull(contract);

        var bindings = authoredBindings?.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal)
                       ?? new Dictionary<string, RuntimeInputBinding>(StringComparer.Ordinal);
        foreach (var input in contract.Inputs.Values.Where(input => !bindings.ContainsKey(input.Key)))
        {
            var policy = ValueProtectionPolicy.InstanceInline;
            var value = input.HasDefault
                ? ValueEnvelope.Inline(input.Type, input.DefaultValue!.Value, policy)
                : input.IsNullable == true
                    ? ValueEnvelope.Absent(input.Type, policy)
                    : throw new InvalidOperationException(
                        $"Test executable omits non-nullable activity input '{input.Key}' without a pinned default.");
            bindings.Add(input.Key, new RuntimeInputBinding(
                input.Key,
                input.Type,
                policy,
                RuntimeInputBindingSource.Literal,
                literal: value));
        }

        return bindings;
    }

    private static bool IsNullable(PropertyInfo property)
    {
        if (Nullable.GetUnderlyingType(property.PropertyType) is not null)
            return true;
        if (property.PropertyType.IsValueType)
            return false;
        return new NullabilityInfoContext().Create(property).ReadState != NullabilityState.NotNull;
    }

    private static object ParseDefault(Type type, string value) =>
        type == typeof(bool) ? bool.Parse(value) :
        type == typeof(int) ? int.Parse(value, CultureInfo.InvariantCulture) :
        type == typeof(TimeSpan) ? TimeSpan.Parse(value, CultureInfo.InvariantCulture) :
        value;

    private static ValueTypeDescriptor ValueType(Type type)
    {
        var reference = TypeReferenceFactory.FromClrType(type, TypeAliasConvention.CanonicalAlias);
        return new ValueTypeDescriptor(reference.Alias, reference.CollectionKind);
    }
}
