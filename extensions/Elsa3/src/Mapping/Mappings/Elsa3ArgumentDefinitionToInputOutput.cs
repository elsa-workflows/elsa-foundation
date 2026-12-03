using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Expressions.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Services;
using Elsa3.Mapping.Conversion;
using Elsa3.Models;

namespace Elsa3.Mapping.Mappings;

/// <summary>
/// Converts an Elsa-3 workflow argument definition to an Elsa-4 input/output definition. Every Elsa 3 storage driver
/// becomes Elsa 4's default storage (no storage driver, so elsa.json); conversion reports a Memory or custom driver as a
/// behaviour warning (<see cref="Elsa3StorageDriverCorrections"/>).
/// <para>
/// An input of a value type that neither accepts null nor has a supported implicit default (a date/time, duration or
/// Guid) converts to that type's nullable companion (<c>DateTime</c> to <c>DateTime?</c>). Elsa 3.6.3 has no required flag and no default on a workflow
/// input, and an input that is not supplied holds null there, never <c>default(T)</c>: <c>WorkflowDefinitionActivity</c>
/// sets the input's variable to the evaluated input or to null, and <c>VariableExtensions.ParseValue</c> keeps null (#6466).
/// </para>
/// </summary>
public sealed class Elsa3ArgumentDefinitionToInputOutput(IWellKnownTypeRegistry wellKnownTypeRegistry)
{
    private readonly IVariableTypeDescriptorCatalog? _typeDescriptors;

    public Elsa3ArgumentDefinitionToInputOutput(IWellKnownTypeRegistry wellKnownTypeRegistry, IVariableTypeDescriptorCatalog typeDescriptors)
        : this(wellKnownTypeRegistry) => _typeDescriptors = typeDescriptors;

    public InputDefinition MapInput(Elsa3WorkflowArgumentDefinition input)
    {
        var type = WidenOptionalInput(ResolveType(input.Type) ?? throw new ArgumentException("Input object does not have the required 'type' property"),
            wellKnownTypeRegistry, _typeDescriptors);
        return new(
            input.Name,
            input.Name,
            MapTypeReference(type),
            StorageDriverType: null,
            $"{input.DisplayName}",
            input.Category,
            IsNullable: SupportsNull(type),
            IsRequired: false,
            Description: input.Description,
            UiHint: input.UiHint);
    }

    public OutputDefinition MapOutput(Elsa3WorkflowArgumentDefinition input)
    {
        var type = ResolveType(input.Type) ?? throw new ArgumentException("Input object does not have the required 'type' property");
        return new(
            input.Name,
            input.Name,
            MapTypeReference(type),
            StorageDriverType: null,
            $"{input.DisplayName}",
            input.Category,
            IsNullable: SupportsNull(type),
            Description: input.Description,
            UiHint: input.UiHint);
    }

    /// <summary>
    /// The type an optional Elsa 3 input converts to: <c>Nullable&lt;T&gt;</c> for a value type that neither accepts null
    /// nor has a supported implicit default, as the input held null in Elsa 3 when it was not supplied; any other type as
    /// it is. A Boolean, number or enum keeps its type and its implicit default (spec 267), and a contributed value type
    /// whose descriptor accepts null keeps its type.
    /// </summary>
    internal static Type WidenOptionalInput(Type type, IWellKnownTypeRegistry wellKnownTypeRegistry, IVariableTypeDescriptorCatalog? typeDescriptors) =>
        type.IsValueType && Nullable.GetUnderlyingType(type) is null && !NullPolicyDefaults.TryGetTypeDefault(type, out _) &&
        !NullPolicyDefaults.AcceptsNull(TypeReferenceFactory.FromClrType(type, wellKnownTypeRegistry.GetAliasOrDefault), wellKnownTypeRegistry, typeDescriptors)
            ? typeof(Nullable<>).MakeGenericType(type)
            : type;

    private Type? ResolveType(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : LegacyClrTypeResolver.Resolve(wellKnownTypeRegistry, value);

    private TypeReference MapTypeReference(Type type) =>
        TypeReferenceFactory.FromClrType(type, wellKnownTypeRegistry.GetAliasOrDefault);

    private static bool SupportsNull(Type type) =>
        !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
}
