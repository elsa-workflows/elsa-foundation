using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;

namespace Elsa3.Mapping.Resolution;

/// <summary>
/// Whether an Elsa 4 catalog activity version is a trigger, by the rule publication classifies trigger nodes by: the
/// catalog's execution type, or <see cref="TriggerActivityAttribute"/> on the CLR type its descriptor names (CLR
/// reconciliation records every CLR activity as an action, so the attribute is the only CLR signal) (#6312).
/// </summary>
internal static class Elsa3ActivityTriggerRule
{
    public static bool IsTrigger(IActivityDefinitionVersion version, IWellKnownTypeRegistry? wellKnownTypeRegistry) =>
        version.ExecutionType == ActivityExecutionType.Trigger || IsClrTrigger(version, wellKnownTypeRegistry);

    private static bool IsClrTrigger(IActivityDefinitionVersion version, IWellKnownTypeRegistry? wellKnownTypeRegistry)
    {
        // A row without a readable descriptor fails publication on its own; it says nothing about a trigger here.
        if (wellKnownTypeRegistry is null ||
            !StringComparer.Ordinal.Equals(version.ConsumerKey, WellKnownRuntimeActivityConsumers.ClrActivity) ||
            version.DescriptorPayload.ValueKind != JsonValueKind.Object)
            return false;

        try
        {
            var descriptor = version.DescriptorPayload.Deserialize<ClrActivityDescriptor>(JsonBaseline.Options);
            return !string.IsNullOrWhiteSpace(descriptor?.TypeAlias) &&
                   wellKnownTypeRegistry.TryGetTypeOrDefault(descriptor.TypeAlias, out var clrType) &&
                   clrType != typeof(object) &&
                   ActivityTypeMetadata.IsTrigger(clrType);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
