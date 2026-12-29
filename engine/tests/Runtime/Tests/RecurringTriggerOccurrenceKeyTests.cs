using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

/// <summary>
/// Pins the occurrence key. It is persisted, and a repeated occurrence is recognized only by deriving the same key again,
/// so these literals must never change.
/// </summary>
public sealed class RecurringTriggerOccurrenceKeyTests
{
    // One occurrence of a Timer start in the default slot of workflow definition "orders-report". The stimulus hash carries
    // both characters the key escapes.
    private const string SlotScopedKey = "recurring:activation-slot%3A13%3Aorders-report%3A7%3Adefault:timer-start:hash%3A50%25:640291502400000000";
    private static readonly DateTimeOffset Occurrence = new(2030, 1, 2, 3, 4, 0, TimeSpan.Zero);

    [Fact]
    public void A_slot_scoped_occurrence_key_names_the_trigger_and_not_its_publication()
    {
        Assert.Equal(SlotScopedKey, SlotScoped("publication-a", "artifact-a").BuildOccurrenceKey());
        Assert.Equal(SlotScopedKey, SlotScoped("publication-b", "artifact-b").BuildOccurrenceKey());
    }

    [Fact]
    public void A_schedule_without_a_slot_has_an_artifact_scoped_occurrence_key()
    {
        var schedule = new RecurringTriggerSchedule(
            RecurringTriggerSchedule.BuildId("artifact-1", "timer-start"), "artifact-1", "timer-start", "Timer", "hash:50%",
            RecurringScheduleKind.Interval, "PT1M", Occurrence, Occurrence.AddHours(-1));

        Assert.Equal("recurring:artifact-1:timer-start:640291502400000000", schedule.BuildOccurrenceKey());
    }

    private static RecurringTriggerSchedule SlotScoped(string activationId, string artifactId) =>
        new(RecurringTriggerSchedule.BuildId(activationId, artifactId, "timer-start"), artifactId, "timer-start", "Timer", "hash:50%",
            RecurringScheduleKind.Interval, "PT1M", Occurrence, Occurrence.AddHours(-1), activationId,
            WorkflowActivationSlotIdentity.Create("orders-report", "default"));
}
