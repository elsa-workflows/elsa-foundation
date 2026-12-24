extern alias ActivityKit;

using Elsa.Activities.Scheduling.Activities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = global::Elsa.Activities;
using Kit = ActivityKit::Elsa.Activities.Testing;
using TimerActivity = Elsa.Activities.Scheduling.Activities.Timer;

namespace Elsa.Activities.Scheduling.Tests;

public sealed class RecurringStartConformanceTests
{
    [Theory]
    [InlineData("PT5M")]
    [InlineData("00:05:00")]
    public Task Timer_replays_its_authored_interval(string interval) =>
        Check<TimerActivity>(activity => activity.Interval = interval, "interval", interval);

    [Theory]
    [InlineData("*/5 * * * *")]
    [InlineData("0 */5 * * * *")]
    public Task Cron_replays_its_authored_expression(string expression) =>
        Check<Cron>(activity => activity.Expression = expression, "expression", expression);

    private static async Task Check<T>(Action<T> bind, string member, string expected) where T : class, Contract.IActivity
    {
        var services = new ServiceCollection();
        new KernelActivitiesSchedulingFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetServices<Contract.ActivityRegistration>(),
            item => item.ImplementationType == typeof(T));
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<T>(
            () => (T)registration.Create(scope.ServiceProvider), async run =>
            {
                var completed = await run.ExecuteAsync(new("run", "start", "-", 0, "effect"));
                Assert.Equal(Contract.ActivityTransitionKind.Complete, completed.Kind);
                Assert.Equal("Done", completed.Outcome);
                Assert.Equal(expected, completed.Result!.Value.GetProperty(member).GetString());
                Assert.Null(completed.Waits);
                Assert.Null(completed.Effects);
            }, (activity, _) => bind(activity)));
    }
}
