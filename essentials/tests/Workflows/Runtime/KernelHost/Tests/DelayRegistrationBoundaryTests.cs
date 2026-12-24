using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Scheduling;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using DelayActivity = Elsa.Activities.Scheduling.Activities.Delay;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class DelayRegistrationBoundaryTests
{
    private const string DelayUnavailable = "Delay is unavailable on this host. Wait for an event or an HTTP request instead.";

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Direct_Delay_checks_the_selected_run_independently_of_the_composed_host(bool composedTimers, bool selectedTimers)
    {
        using var provider = Services(new(Timers: composedTimers));
        using var scope = provider.CreateScope();
        var installed = Installed(scope.ServiceProvider);
        var delay = Assert.Single(installed, registration => registration.Descriptor.Type == Types.Delay);
        var executable = DelayExecutable();
        Assert.Equal(composedTimers ? null : DelayUnavailable, delay.Unavailable);
        Assert.Null(LegacyActivitySource.BridgeFor(delay));
        var registry = new KernelActivityRegistry(installed, []);
        if (composedTimers)
            Assert.NotNull(NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry).Root.Hosted);
        else
            Assert.Equal(DelayUnavailable, Assert.Throws<NativeMappingRefusedException>(() =>
                NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry)).Reason);

        var selected = new KernelHostCapabilities(Schedules: false, Timers: selectedTimers);
        if (selectedTimers)
            Assert.NotNull(Map(executable, installed, selected).Root.Hosted);
        else
        {
            var refused = Assert.Throws<NativeMappingRefusedException>(() => Map(executable, installed, selected));
            Assert.Equal("delay", refused.Node);
            Assert.Equal(DelayUnavailable, refused.Reason);
        }
    }

    [Fact]
    public void Schedule_admission_still_refuses_Timer_and_Cron_independently_of_Delay()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var installed = Installed(scope.ServiceProvider);
        var schedulesOff = new KernelHostCapabilities(Schedules: false);
        Assert.NotNull(Map(DelayExecutable(), installed, schedulesOff).Root.Hosted);
        var timer = Executable(Node("timer", Types.Timer, [Literal("Interval", "00:00:02", "TimeSpan")]));
        var cron = Executable(Node("cron", "Elsa.Cron", [Literal("Expression", "0 * * * *", "String")]));
        Assert.Equal("Timer triggers are unavailable on this host. Choose another workflow start.",
            Assert.Throws<NativeMappingRefusedException>(() => Map(timer, installed, schedulesOff)).Reason);
        Assert.Equal("Cron triggers are unavailable on this host. Choose another workflow start.",
            Assert.Throws<NativeMappingRefusedException>(() => Map(cron, installed, schedulesOff)).Reason);
    }

    [Fact]
    public void Direct_Delay_keeps_the_exact_legacy_descriptor_and_registration_identity()
    {
        using var provider = Services();
        using var scope = provider.CreateScope();
        var installed = Assert.Single(Installed(scope.ServiceProvider), registration => registration.Descriptor.Type == Types.Delay);
        var old = Assert.Single(new LegacyActivitySource(
            [new RuntimeActivityRegistration(typeof(DelayActivity))], scope.ServiceProvider).Activities());
        Assert.Equal(JsonSerializer.Serialize(old.Descriptor), JsonSerializer.Serialize(installed.Descriptor));
        Assert.Equal(old.KeyPrefix, installed.KeyPrefix);
        Assert.Equal(old.BindingImplementationType, installed.BindingImplementationType);
        Assert.True(installed.FactoryBindsDeclaredImplementation);
        Assert.IsType<DelayActivity>(installed.Create(scope.ServiceProvider));
        Assert.DoesNotContain(scope.ServiceProvider.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == typeof(DelayActivity));
    }

    private static ServiceProvider Services(KernelHostCapabilities? capabilities = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IRuntimeActivityCapabilities>(capabilities ?? KernelHostCapabilities.All);
        new KernelActivitiesSchedulingFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    private static IReadOnlyList<Activities.ActivityRegistration> Installed(IServiceProvider scope) =>
        scope.GetServices<Activities.ActivityRegistration>()
            .Concat(new LegacyActivitySource(scope.GetServices<RuntimeActivityRegistration>(), scope).Activities()).ToArray();

    private static WorkflowExecutable DelayExecutable() =>
        Executable(Node("delay", Types.Delay, [Literal("Duration", "00:00:02", "TimeSpan")]));

    private static Native.Workflow Map(WorkflowExecutable executable, IEnumerable<Activities.ActivityRegistration> installed,
        KernelHostCapabilities capabilities) =>
        NativeExecutableMapper.MapForRun(executable, capabilities, definition: null, activityRegistry: new KernelActivityRegistry(installed, []));
}
