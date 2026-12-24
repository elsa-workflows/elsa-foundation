using CShells.Features;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Activities.Scheduling;

/// <summary>Provides authored scheduling activities and isolated schedule Test Runs for Actor Foundation shells.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Runtime")]
[ShellFeature(
    name: "KernelActivitiesScheduling",
    DisplayName = "Kernel Activities Scheduling",
    Description = "Supports authored Delay, Timer, and Cron on Actor Foundation and isolated fire-once Timer/Cron Test Runs.",
    DependsOn = new object[] { "WorkflowsRuntimeScheduleCalculation" })]
public sealed class KernelActivitiesSchedulingFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddActivity<Activities.Timer>(options => options.UnavailableWithout(host => host.Schedules,
            "Timer triggers are unavailable on this host. Choose another workflow start."));
        services.AddActivity<Cron>(options => options.UnavailableWithout(host => host.Schedules,
            "Cron triggers are unavailable on this host. Choose another workflow start."));
        services.AddActivity<Delay>(options => options.UnavailableWithout(host => host.Timers,
            "Delay is unavailable on this host. Wait for an event or an HTTP request instead."));

        services.TryAddEnumerable(ServiceDescriptor.KeyedSingleton<ITriggerIndex, SchedulingTriggerIndex>(TriggerReach.Recurrence));
        services.TryAddSingleton<KernelWorkflowScheduleActivities>();
        services.TryAddSingleton<KernelTimerTestRunIntervalPolicy>();
        services.TryAddEnumerable(new[]
        {
            ServiceDescriptor.Scoped<ITestRunTriggerDriver, TimerTestRunDriver>(),
            ServiceDescriptor.Scoped<ITestRunTriggerDriver, CronTestRunDriver>()
        });

        services.TryAddEnumerable(new[]
        {
            ServiceDescriptor.Singleton<IActivityTriggerStimulusProvider, TimerTriggerStimulusProvider>(),
            ServiceDescriptor.Singleton<IActivityTriggerStimulusProvider, CronTriggerStimulusProvider>()
        });
    }
}
