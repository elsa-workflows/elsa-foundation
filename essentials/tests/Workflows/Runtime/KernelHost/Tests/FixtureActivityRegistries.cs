using Microsoft.Extensions.DependencyInjection;
using Elsa.Workflows.Runtime.KernelHost.TestSupport;
using Activities = Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

internal static partial class Compiled
{
    public static void RegisterFixtureActivities(IServiceCollection services) =>
        services.AddSingleton<Activities.IActivityRegistry>(provider =>
        {
            using var scope = provider.CreateScope();
            var capabilities = provider.GetService<KernelServing>()?.WithPrototypeHttp().Capabilities ?? KernelHostCapabilities.All;
            var scripts = ScriptSource(scope.ServiceProvider).Activities().ToArray();
            return FixtureActivityRegistry(capabilities, additional: scripts);
        });

    public static Activities.IActivityRegistry FixtureActivityRegistry(KernelHostCapabilities capabilities,
        IEnumerable<Activities.IActivitySource>? sources = null, IEnumerable<Activities.ActivityRegistration>? additional = null)
    {
        var registrations = Kernel.Native.NativeActivityCatalog.Supported.Concat(Kernel.Native.PrototypeCompositeCatalog.Supported)
            .Concat(PrototypeExecutableMapper.WaitingActivities)
            .Concat(TestSupport.PrototypeHttpMapping.Supported)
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
                "Elsa.CreateUserTask" when !capabilities.UserTaskWaits => "This shell must serve Actor User Tasks to create a user task or form wait.",
                "Elsa.HttpEndpoint" when !capabilities.HttpEndpoints => "Select Kernel Activities HTTP on the shell to use HTTP Endpoint.",
                _ => null
            }), pair.Value));
        return new Activities.ActivityRegistry(registrations.Concat(PrimitiveRegistrations.Values).Concat(additional ?? []), sources);
    }
}
