extern alias ActivityKit;

using System.Text.Json;
using Elsa.Activities.Primitives;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = global::Elsa.Activities;
using EventActivity = Elsa.Activities.Primitives.Activities.Event;
using Kit = ActivityKit::Elsa.Activities.Testing;

namespace Elsa.Activities.Runtime.Tests;

public sealed class EventConformanceTests
{
    private static readonly Contract.ActivityExecutionContext Context = new("run", "event", "-", 0, "effect");
    private static readonly DateTimeOffset Deadline = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Event_replays_broadcast_and_correlated_waits(bool cancel) => Check(async run =>
    {
        var suspended = await run.ExecuteAsync(Context);
        Assert.Equal(Contract.ActivityTransitionKind.Suspend, suspended.Kind);
        Assert.Collection(suspended.Waits!, broadcast =>
        {
            var wait = Assert.IsType<Contract.Wait.Event>(broadcast);
            Assert.Equal("event:Signed", wait.Key);
            Assert.Equal(Deadline, wait.MatchDeadline);
        }, correlated =>
        {
            var wait = Assert.IsType<Contract.Wait.Event>(correlated);
            Assert.StartsWith("event-correlation:", wait.Key);
            Assert.Equal(Deadline, wait.MatchDeadline);
        });

        if (cancel)
        {
            Assert.Null(await run.CancelAsync(Context));
            Assert.Null(run.State);
            return;
        }

        var payload = JsonSerializer.SerializeToElement(new { approved = true });
        var completed = await run.ResumeAsync(Context, payload);
        Assert.Equal(Contract.ActivityTransitionKind.Complete, completed.Kind);
        Assert.Equal("Done", completed.Outcome);
        var result = Assert.IsType<JsonElement>(completed.Result);
        Assert.Equal("Signed", result.GetProperty("eventName").GetString());
        Assert.True(JsonElement.DeepEquals(payload, result.GetProperty("payload")));
        Assert.Null(completed.Waits);
    });

    [Fact]
    public Task Event_refuses_an_invalid_match_deadline_before_waiting() => Check(async run =>
    {
        var faulted = await run.ExecuteAsync(Context);
        Assert.Equal(Contract.ActivityTransitionKind.Fault, faulted.Kind);
        Assert.Equal("event.deadline-invalid", faulted.Fault?.Code);
        Assert.Null(faulted.Waits);
    }, invalidDeadline: true);

    private static async Task Check(Func<Kit.ActivityScenarioRun<EventActivity>, Task> scenario, bool invalidDeadline = false)
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetServices<Contract.ActivityRegistration>(),
            item => item.ImplementationType == typeof(EventActivity));
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<EventActivity>(
            () => (EventActivity)registration.Create(scope.ServiceProvider), scenario, (activity, _) =>
            {
                activity.EventName = "Signed";
                activity.CorrelationId = "order-7";
                activity.CanStartWorkflow = false;
                activity.ExpiresAt = Deadline;
                if (invalidDeadline) activity.RegisteredMatchDeadline = JsonSerializer.SerializeToElement("invalid");
            }));
    }
}
