extern alias ActivityContracts;

using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Scheduling.Activities;

internal static class SchedulingRegistration
{
    internal static Contracts.ActivityRuntimeCapabilities ReadCapabilities(IServiceProvider services)
    {
        var capabilities = services.GetService<IRuntimeActivityCapabilities>();
        return new(capabilities?.Schedules ?? true, capabilities?.Timers ?? true,
            capabilities?.Children ?? true, capabilities?.RequestEndpoints ?? true);
    }

    internal static Contracts.ActivityRegistration RegisterRecurrence<TActivity, TResult>(IServiceProvider services,
        string activityType, string icon, string inputName, string resultPath, Func<IServiceProvider, TActivity> create)
        where TActivity : class, Contracts.IActivity
    {
        var type = typeof(TActivity);
        var name = type.Name;
        var text = TypeReferenceFactory.FromClrType(typeof(string), TypeAliasConvention.CanonicalAlias);
        var result = TypeReferenceFactory.FromClrType(typeof(TResult), TypeAliasConvention.CanonicalAlias);
        var input = new Contracts.ActivityInputDescriptor(inputName, text.Alias, Required: true)
        {
            CollectionKind = text.CollectionKind.ToString(),
            DisplayName = inputName,
            SecretBindingRefusal = Contracts.SecretBindingRefusalReason.FixedAtPublish
        };
        var output = new Contracts.ActivityOutputDescriptor("Result", text.Alias, resultPath)
        {
            CollectionKind = text.CollectionKind.ToString(),
            DisplayName = inputName
        };
        var descriptor = new Contracts.ActivityDescriptor(activityType, ActivityTypeMetadata.GetRegisteredVersion(type),
            Contracts.ActivityKind.Leaf, [input], [output], [], [], Structure: null, IsTrigger: true,
            Contracts.SideEffectProfile.External, EffectFree: false, WaitsOnTimerOnly: false, Background: null,
            new Contracts.ActivityPresentation(name, Icon: icon))
        {
            Result = new Contracts.ActivityResultDescriptor(result.Alias, result.CollectionKind.ToString())
        };
        return new(type, descriptor, ReadCapabilities(services),
            selected => selected.Schedules ? null : $"{name} triggers are unavailable on this host. Choose another workflow start.",
            create);
    }
}
