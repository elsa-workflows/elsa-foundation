global using static Elsa.Workflows.Runtime.KernelHost.Tests.FixtureActivityRegistries;

using Microsoft.Extensions.DependencyInjection;
using Activities = Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

internal static class FixtureActivityRegistries
{
    public static void RegisterFixtureActivities(IServiceCollection services) =>
        services.AddSingleton<Activities.IActivityRegistry>(provider =>
            FixtureActivityRegistry(provider.GetService<KernelServing>()?.Capabilities ?? KernelHostCapabilities.All));

    public static Activities.IActivityRegistry FixtureActivityRegistry(KernelHostCapabilities capabilities,
        IEnumerable<Activities.IActivitySource>? sources = null)
    {
        var registrations = Kernel.Native.NativeActivityCatalog.Supported.Select(pair => LegacyActivitySource.Register(new Activities.ActivityRegistration(
            new Activities.ActivityDescriptor(pair.Key, "1.0.0", Activities.ActivityKind.Leaf, [], [], ["Done"], [], null, false,
                Activities.SideEffectProfile.External, false, false, null, new(pair.Key)),
            _ => throw new InvalidOperationException("The native bridge executes the fixture activity."), pair.Key switch
            {
                "Elsa.Timer" or "Elsa.Cron" when !capabilities.Schedules => KernelHostCapabilities.SchedulesUnavailable,
                "Elsa.Delay" when !capabilities.Timers => KernelHostCapabilities.DelayUnavailable,
                "Elsa.DispatchWorkflow" when !capabilities.Children => KernelHostCapabilities.DispatchUnavailable,
                "Elsa.CreateUserTask" when !capabilities.UserTaskWaits => "This shell must serve Actor User Tasks to create a user task or form wait.",
                "Elsa.EvaluateDecision" when !capabilities.Decisions => "Select Actor Decision Workflows on this shell to use Evaluate Decision.",
                "Elsa.HttpEndpoint" when !capabilities.HttpEndpoints => "Select Kernel Activities HTTP on the shell to use HTTP Endpoint.",
                _ => null
            }), pair.Value, pair.Value));
        return new Activities.ActivityRegistry(registrations, sources);
    }
}
