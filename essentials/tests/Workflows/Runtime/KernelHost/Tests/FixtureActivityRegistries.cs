using Microsoft.Extensions.DependencyInjection;
using Elsa.Workflows.Runtime.KernelHost.TestSupport;
using Activities = Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

internal static partial class Compiled
{
    internal const string FixtureDelayUnavailable =
        "Delay doesn't run on this host yet. Remove it, or wait for an event or an HTTP request instead.";

    internal const string FixtureDispatchUnavailable =
        "Dispatch Workflow doesn't run on this host yet. Remove it, or start the other workflow from an HTTP endpoint or an event.";

    public static void RegisterFixtureActivities(IServiceCollection services, bool projectPrototypeRequests = true,
        params Activities.ActivityRegistration[] additional)
    {
        new Elsa.Activities.Scripting.ActivitiesScriptingFeature().ConfigureServices(services);
        services.AddSingleton<Activities.IActivityRegistry>(provider =>
        {
            using var scope = provider.CreateScope();
            var serving = provider.GetService<KernelServing>();
            if (projectPrototypeRequests) serving?.WithPrototypeHttp();
            var capabilities = serving?.Capabilities ?? KernelHostCapabilities.All;
            var installedSchedules = scope.ServiceProvider.GetServices<Activities.ActivityRegistration>()
                .Where(registration => serving?.OwnsRecurringTrigger(registration.Descriptor.Type) == true);
            Activities.ActivityRegistration[] installed = [ScriptRegistration(scope.ServiceProvider), .. installedSchedules, .. additional];
            return FixtureActivityRegistry(capabilities, additional: installed);
        });
    }

    /// <summary>The registration that <c>AddActivity</c> makes for a class.</summary>
    public static Activities.ActivityRegistration RegistrationOf<TActivity>() where TActivity : class, Activities.IActivityImplementation
    {
        var services = new ServiceCollection();
        Activities.ActivityServiceCollectionExtensions.AddActivity<TActivity>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<Activities.ActivityRegistration>();
    }

    public static Activities.IActivityRegistry FixtureActivityRegistry(KernelHostCapabilities capabilities,
        IEnumerable<Activities.IActivitySource>? sources = null, IEnumerable<Activities.ActivityRegistration>? additional = null)
    {
        var extra = (additional ?? []).ToArray();
        var installed = extra.Select(registration => registration.Descriptor.Type).ToHashSet(StringComparer.Ordinal);
        var registrations = Kernel.Native.PrototypeCompositeCatalog.Supported
            .Concat(PrototypeExecutableMapper.WaitingActivities)
            .Concat(TestSupport.PrototypeHttpMapping.Supported)
            .Where(pair => !installed.Contains(pair.Key))
            .Select(pair => PrototypeExecutableMapper.Register(new Activities.ActivityRegistration(
            new Activities.ActivityDescriptor(pair.Key, VersionOf(pair.Key), Activities.ActivityKind.Leaf,
                pair.Key == Types.Dispatch ? [new("WorkflowDefinitionId", "String", Required: true, WorkflowReference: true)] : [], [], ["Done"], [], null, false,
                Activities.SideEffectProfile.External,
                pair.Value.IsDefined(typeof(Kernel.Native.EffectFreeAttribute), inherit: false),
                pair.Value.IsDefined(typeof(Kernel.Native.TimerWaitAttribute), inherit: false), null, new(pair.Key)),
            _ => throw new InvalidOperationException("The native bridge executes the fixture activity."), pair.Key switch
            {
                "Elsa.Timer" or "Elsa.Cron" when !capabilities.Schedules => KernelHostCapabilities.SchedulesUnavailable,
                "Elsa.Delay" when !capabilities.Timers => FixtureDelayUnavailable,
                "Elsa.DispatchWorkflow" when !capabilities.Children => FixtureDispatchUnavailable,
                "Elsa.HttpEndpoint" when !capabilities.RequestEndpoints => "Select Kernel Activities HTTP on the shell to use HTTP Endpoint.",
                _ => null
            }), pair.Value));
        // A composed host can already supply the same primitive. Keep its actual registrations intact.
        var primitives = PrimitiveRegistrations.Values.Where(fixture => !extra.Any(item =>
            item.Descriptor.Type == fixture.Descriptor.Type && item.Descriptor.Version == fixture.Descriptor.Version &&
            item.ImplementationType == fixture.ImplementationType));
        return new Activities.ActivityRegistry(registrations.Concat(primitives).Concat(extra), sources);
    }
}
