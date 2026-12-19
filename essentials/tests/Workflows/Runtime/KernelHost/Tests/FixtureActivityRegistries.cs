using Microsoft.Extensions.DependencyInjection;
using Elsa.Workflows.Runtime.KernelHost.TestSupport;
using Activities = Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

internal static partial class Compiled
{
    public static void RegisterFixtureActivities(IServiceCollection services, bool projectPrototypeRequests = true) =>
        services.AddSingleton<Activities.IActivityRegistry>(provider =>
        {
            using var scope = provider.CreateScope();
            var serving = provider.GetService<KernelServing>();
            if (projectPrototypeRequests) serving?.WithPrototypeHttp();
            var capabilities = serving?.Capabilities ?? KernelHostCapabilities.All;
            var installedSchedules = scope.ServiceProvider.GetServices<Activities.IActivitySource>().OfType<LegacyActivitySource>()
                .SelectMany(source => source.Activities())
                .Where(registration => serving?.OwnsRecurringTrigger(registration.Descriptor.Type) == true);
            var installed = ScriptSource(scope.ServiceProvider).Activities().Concat(installedSchedules).ToArray();
            return FixtureActivityRegistry(capabilities, additional: installed);
        });

    public static Activities.IActivityRegistry FixtureActivityRegistry(KernelHostCapabilities capabilities,
        IEnumerable<Activities.IActivitySource>? sources = null, IEnumerable<Activities.ActivityRegistration>? additional = null)
    {
        var extra = (additional ?? []).ToArray();
        var installed = extra.Select(registration => registration.Descriptor.Type).ToHashSet(StringComparer.Ordinal);
        var registrations = Kernel.Native.NativeActivityCatalog.Supported.Concat(Kernel.Native.PrototypeCompositeCatalog.Supported)
            .Concat(PrototypeExecutableMapper.WaitingActivities)
            .Concat(TestSupport.PrototypeHttpMapping.Supported)
            .Where(pair => !installed.Contains(pair.Key))
            .Select(pair => PrototypeExecutableMapper.Register(new Activities.ActivityRegistration(
            new Activities.ActivityDescriptor(pair.Key, "1.0.0", Activities.ActivityKind.Leaf, [], [], ["Done"], [], null, false,
                Activities.SideEffectProfile.External,
                pair.Value.IsDefined(typeof(Kernel.Native.EffectFreeAttribute), inherit: false),
                pair.Value.IsDefined(typeof(Kernel.Native.TimerWaitAttribute), inherit: false), null, new(pair.Key)),
            _ => throw new InvalidOperationException("The native bridge executes the fixture activity."), pair.Key switch
            {
                "Elsa.Timer" or "Elsa.Cron" when !capabilities.Schedules => KernelHostCapabilities.SchedulesUnavailable,
                "Elsa.Delay" when !capabilities.Timers => KernelHostCapabilities.DelayUnavailable,
                "Elsa.DispatchWorkflow" when !capabilities.Children => KernelHostCapabilities.DispatchUnavailable,
                "Elsa.HttpEndpoint" when !capabilities.RequestEndpoints => "Select Kernel Activities HTTP on the shell to use HTTP Endpoint.",
                _ => null
            }), pair.Value));
        return new Activities.ActivityRegistry(registrations.Concat(PrimitiveRegistrations.Values).Concat(extra), sources);
    }
}
