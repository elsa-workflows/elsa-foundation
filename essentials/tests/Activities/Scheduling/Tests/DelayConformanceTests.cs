extern alias ActivityKit;

using Elsa.Activities.Scheduling.Activities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = global::Elsa.Activities;
using Kit = ActivityKit::Elsa.Activities.Testing;

namespace Elsa.Activities.Scheduling.Tests;

public sealed class DelayConformanceTests
{
    private static readonly Contract.ActivityExecutionContext Context = new("run", "delay", "-", 0, "effect");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Delay_replays_one_timer_wait(bool cancel) => Check(TimeSpan.FromSeconds(4), async run =>
    {
        var suspended = await run.ExecuteAsync(Context);
        Assert.Equal(Contract.ActivityTransitionKind.Suspend, suspended.Kind);
        var timer = Assert.IsType<Contract.Wait.Delay>(Assert.Single(suspended.Waits!));
        Assert.Equal(TimeSpan.FromSeconds(4), timer.Duration);
        Assert.True(suspended.State!.Value.GetBoolean());

        if (cancel)
        {
            Assert.Null(await run.CancelAsync(Context));
            Assert.Null(run.State);
            return;
        }

        var completed = await run.ResumeAsync(Context);
        Assert.Equal(Contract.ActivityTransitionKind.Complete, completed.Kind);
        Assert.Equal("{}", completed.Result!.Value.GetRawText());
        Assert.Null(completed.Waits);
        Assert.Null(completed.Effects);
    });

    [Fact]
    public Task Negative_delay_faults_without_issuing_a_timer() => Check(TimeSpan.FromSeconds(-1), async run =>
    {
        var faulted = await run.ExecuteAsync(Context);
        Assert.Equal(Contract.ActivityTransitionKind.Fault, faulted.Kind);
        Assert.Equal("delay.duration.invalid", faulted.Fault?.Code);
        Assert.Null(faulted.Waits);
    });

    private static async Task Check(TimeSpan duration, Func<Kit.ActivityScenarioRun<Delay>, Task> scenario)
    {
        var services = new ServiceCollection();
        new KernelActivitiesSchedulingFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetServices<Contract.ActivityRegistration>(),
            item => item.ImplementationType == typeof(Delay));
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<Delay>(
            () => (Delay)registration.Create(scope.ServiceProvider), scenario,
            (activity, _) => activity.Duration = duration));
    }
}
