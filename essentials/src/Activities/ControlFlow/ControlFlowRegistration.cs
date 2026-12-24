extern alias ActivityContracts;

using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.ControlFlow;

internal static class ControlFlowRegistration
{
    internal static Contracts.ActivityRegistration Create<T>(
        string key, string icon, Contracts.ActivityStructureDescriptor structure,
        Contracts.ActivityInputDescriptor[] inputs, Contracts.ActivitySlotDescriptor[] slots, string[]? outcomes = null)
        where T : Contracts.CompositeActivity, new()
    {
        var type = typeof(T);
        var unit = TypeReferenceFactory.FromClrType(typeof(ActivityUnit), TypeAliasConvention.CanonicalAlias);
        var descriptor = new Contracts.ActivityDescriptor(key, ActivityTypeMetadata.GetRegisteredVersion(type),
            Contracts.ActivityKind.Composite, inputs, [], outcomes ?? [], slots, structure,
            IsTrigger: false, Contracts.SideEffectProfile.ReplaySafe, EffectFree: false, WaitsOnTimerOnly: false, Background: null,
            new Contracts.ActivityPresentation(type.Name, Icon: icon))
        {
            Result = new Contracts.ActivityResultDescriptor(unit.Alias, unit.CollectionKind.ToString())
        };
        return new(type, descriptor, static _ => new T());
    }

    internal static Contracts.ActivityInputDescriptor Input<T>(string name)
    {
        var reference = TypeReferenceFactory.FromClrType(typeof(T), TypeAliasConvention.CanonicalAlias);
        return new(name, reference.Alias, Required: false)
        {
            CollectionKind = reference.CollectionKind.ToString(),
            DisplayName = name
        };
    }
}
