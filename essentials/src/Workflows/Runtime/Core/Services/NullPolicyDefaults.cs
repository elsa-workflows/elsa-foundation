using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using System.Text.Json;

namespace Elsa.Workflows.Runtime.Core.Services;

/// <summary>
/// The supported type defaults for an omitted input of a .NET activity and explicit default-on-null substitution.
/// An authored member (a variable, a workflow input or output, an activity-definition contract member) accepts null
/// whatever its type and has no type default (ADR 0045 §2); only an input of a .NET activity can be non-nullable,
/// and it carries that in its own declaration.
/// </summary>
public static class NullPolicyDefaults
{
    /// <summary>Enforces a declared target's null contract on a workflow write, preserving its protection policy.</summary>
    public static ValueEnvelope NormalizeNull(ValueEnvelope value, bool acceptsNull, WorkflowValuePolicies policies,
        string target, IWellKnownTypeRegistry? registry = null, IExecutionWarningSink? warnings = null)
    {
        if (value.Presence != ValuePresence.ExplicitNull || acceptsNull)
            return value;
        object? typeDefault = null;
        var supported = value.Type.CollectionKind == CollectionKind.Single &&
            (registry is not null && registry.TryGetTypeOrDefault(value.Type.Alias, out var clrType)
                ? TryGetTypeDefault(clrType, out typeDefault)
                : TryGetTypeDefault(value.Type.Alias, out typeDefault));
        if (!policies.DefaultOnNull || !supported)
            throw new NullContractViolationException(target);
        warnings?.Report(new ExecutionWarning("VF-NULL-001", $"{target} used its type default because DefaultOnNull is enabled.", ExecutionWarningSeverity.Information));
        return ValueEnvelope.Inline(value.Type, JsonSerializer.SerializeToElement(typeDefault, typeDefault!.GetType(), JsonBaseline.Options), value.Policy);
    }

    /// <summary>Resolves contributed scalar aliases, including enum zero, through the activated type registry.</summary>
    public static bool TryGetTypeDefault(string alias, IWellKnownTypeRegistry? registry, out object? value) =>
        registry is not null && registry.TryGetTypeOrDefault(alias, out var type)
            ? TryGetTypeDefault(type, out value) : TryGetTypeDefault(alias, out value);

    /// <summary>Finds a default for a built-in scalar alias. Reference, JSON, date and duration types have none.</summary>
    public static bool TryGetTypeDefault(string alias, out object? value)
    {
        value = alias switch
        {
            "Boolean" or "System.Boolean" => false,
            "Byte" or "System.Byte" => (byte)0,
            "SByte" or "System.SByte" => (sbyte)0,
            "Int16" or "System.Int16" => (short)0,
            "UInt16" or "System.UInt16" => (ushort)0,
            "Int32" or "System.Int32" => 0,
            "UInt32" or "System.UInt32" => 0u,
            "Int64" or "System.Int64" => 0L,
            "UInt64" or "System.UInt64" => 0UL,
            "Single" or "System.Single" => 0f,
            "Double" or "System.Double" => 0d,
            "Decimal" or "System.Decimal" => 0m,
            _ => null
        };
        return value is not null;
    }

    /// <summary>Finds a default for a Boolean, numeric primitive or enum. Nullable and collection types have none.</summary>
    public static bool TryGetTypeDefault(Type type, out object? value)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.IsEnum)
        {
            value = Enum.ToObject(type, 0);
            return true;
        }
        return TryGetTypeDefault(type.FullName ?? type.Name, out value);
    }

    private sealed class NullContractViolationException(string target) : InvalidOperationException($"VF-ACT-004: {target} does not accept null."), IValueFreeExpressionFailure
    {
        public string ValueFreeMessage => "VF-ACT-004: The assignment target does not accept null. Assign a non-null value, or enable DefaultOnNull for a target with a supported type default.";
    }
}
