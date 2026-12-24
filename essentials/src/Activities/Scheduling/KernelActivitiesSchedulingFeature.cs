extern alias ActivityContracts;

using CShells.Features;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Contracts = ActivityContracts::Elsa.Activities;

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
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Activities.Timer),
            Availability: capabilities => capabilities is { Schedules: false }
                ? "Timer triggers are unavailable on this host. Choose another workflow start."
                : null) { IsIndependentGraphEntry = true, PersistedFrameType = "Kernel.Native.Timer" });
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Activities.Cron),
            Availability: capabilities => capabilities is { Schedules: false }
                ? "Cron triggers are unavailable on this host. Choose another workflow start."
                : null) { IsIndependentGraphEntry = true, PersistedFrameType = "Kernel.Native.Cron" });
        services.AddSingleton(new RuntimeActivityRegistration(typeof(Activities.Delay),
            Availability: capabilities => capabilities is { Timers: false }
                ? "Delay is unavailable on this host. Wait for an event or an HTTP request instead."
                : null)
        {
            PersistedFrameType = "Kernel.Native.Delay",
            ReadsVersionZeroWaitState = true
        });

        services.TryAddEnumerable(ServiceDescriptor.KeyedSingleton<Contracts.ITriggerIndex, SchedulingTriggerIndex>(Contracts.TriggerReach.Recurrence));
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
