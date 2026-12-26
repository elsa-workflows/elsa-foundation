using System.Text.Json;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Workflows.Runtime.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Timer = Elsa.Activities.Scheduling.Activities.Timer;

namespace Elsa.Activities.Scheduling.Tests;

public sealed class SchedulingTriggerIndexTests
{
    [Fact]
    public void The_module_indexes_interval_and_calendar_starts_with_identity_stable_across_publication()
    {
        using var services = Module();
        var index = services.GetRequiredKeyedService<ITriggerIndex>(TriggerReach.Recurrence);
        var timer = Candidate(Timer.ActivityType, nameof(Timer.Interval), "PT3S");
        var cron = Candidate(Cron.ActivityType, nameof(Cron.Expression), "*/30 * * * * *");

        var timerStart = Assert.Single(index.Check([timer], []).Starts).Value;
        Assert.Equal(TriggerReach.Recurrence, timerStart.Reach);
        Assert.Equal(new Recurrence.Interval(TimeSpan.FromSeconds(3)), timerStart.Recurrence);
        Assert.Equal("schedule-start:definition:trigger", timerStart.Key);
        Assert.Equal(timerStart, Assert.Single(index.Check([timer with { Workflow = "replacement" }], []).Starts).Value);

        var cronStart = Assert.Single(index.Check([cron], []).Starts).Value;
        Assert.Equal(TriggerReach.Recurrence, cronStart.Reach);
        Assert.Equal(new Recurrence.Cron("*/30 * * * * *"), cronStart.Recurrence);
        Assert.Equal(timerStart.Key, cronStart.Key);
        var conflicting = index.Check([timer], [timer with { Start = timerStart }]);
        Assert.Empty(conflicting.Starts);
        Assert.Equal("schedule.start.conflict", Assert.Single(conflicting.Refusals).Code);
    }

    [Theory]
    [InlineData(Timer.ActivityType, nameof(Timer.Interval), "PT0.5S")]
    [InlineData(Cron.ActivityType, nameof(Cron.Expression), "invalid cron")]
    public void The_module_refuses_invalid_recurrence_and_non_entry_placement(string type, string inputName, string invalid)
    {
        using var services = Module();
        var index = services.GetRequiredKeyedService<ITriggerIndex>(TriggerReach.Recurrence);
        var candidate = Candidate(type, inputName, invalid);

        var invalidRecurrence = index.Check([candidate], []);
        Assert.Empty(invalidRecurrence.Starts);
        Assert.Equal("schedule.start.recurrence", Assert.Single(invalidRecurrence.Refusals).Code);
        var misplaced = index.Check([candidate with { StartsRun = false }], []);
        Assert.Empty(misplaced.Starts);
        Assert.Equal("schedule.start.placement", Assert.Single(misplaced.Refusals).Code);
    }

    [Fact]
    public void The_module_registers_alongside_an_existing_recurrence_index()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IRecurringScheduleCalculator, RecurringScheduleCalculator>();
        services.AddKeyedSingleton<ITriggerIndex, OtherRecurrence>(TriggerReach.Recurrence);
        new KernelActivitiesSchedulingFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();

        var indexes = provider.GetKeyedServices<ITriggerIndex>(TriggerReach.Recurrence).ToArray();
        Assert.Collection(indexes,
            index => Assert.IsType<OtherRecurrence>(index),
            index => Assert.Contains(Timer.ActivityType, index.ActivityTypes));
    }

    private sealed class OtherRecurrence : ITriggerIndex
    {
        public string KeyPrefix => "external-schedule";
        public IReadOnlySet<string> ActivityTypes { get; } = new HashSet<string> { "External.RecurringActivity" };
        public TriggerCheck Check(IReadOnlyList<ServedTrigger> candidates, IReadOnlyList<ServedTrigger> served) =>
            new(new Dictionary<string, TriggerStart>(), []);
        public ValueTask ApplyAsync(IReadOnlyList<ServedTrigger> triggers, long generation, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private static ServiceProvider Module()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IRecurringScheduleCalculator, RecurringScheduleCalculator>();
        new KernelActivitiesSchedulingFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    private static ServedTrigger Candidate(string type, string inputName, string value) =>
        new("definition", "artifact", "trigger", type,
            new Dictionary<string, JsonElement> { [inputName] = JsonSerializer.SerializeToElement(value) },
            new HashSet<string> { inputName }, StartsRun: true);
}
