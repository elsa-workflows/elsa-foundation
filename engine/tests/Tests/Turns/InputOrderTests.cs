using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using Elsa.Workflows.Engine.Turns;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Turns;

public sealed class InputOrderTests
{
    private const string Workflow = "orders/1";

    [Fact]
    public void Of_two_rows_seen_at_the_same_moment_the_one_written_first_is_first()
    {
        var command = Row(Kinds.Suspend, seq: 2, seenAt: 10);

        Assert.True(InputOrder.BeforeRecoveryControl(Row("note", seq: 1, seenAt: 10, seenOrder: 2), command));
        Assert.False(InputOrder.BeforeRecoveryControl(Row("note", seq: 3, seenAt: 10, seenOrder: 2), command));
    }

    [Fact]
    public void A_timer_written_before_the_command_is_before_it_only_if_it_was_due_by_then()
    {
        var command = Row(Kinds.Suspend, seq: 2, seenAt: 10);

        Assert.True(InputOrder.BeforeRecoveryControl(Row("timer", seq: 1, seenAt: 10, due: 5), command));
        Assert.True(InputOrder.BeforeRecoveryControl(Row("timer", seq: 1, seenAt: 10, due: 10), command));
        Assert.False(InputOrder.BeforeRecoveryControl(Row("timer", seq: 1, seenAt: 10, due: 20), command));
    }

    [Fact]
    public void A_timer_that_is_not_an_earlier_row_must_be_due_before_the_cut_or_at_it_and_seen_first()
    {
        var command = Row(Kinds.Suspend, seq: 1, seenAt: 10, seenOrder: 5);

        Assert.True(InputOrder.BeforeRecoveryControl(InMemory("timer", seenAt: 9, seenOrder: 4, due: 8), command));
        Assert.True(InputOrder.BeforeRecoveryControl(InMemory("timer", seenAt: 9, seenOrder: 4, due: 10), command));
        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("timer", seenAt: 9, seenOrder: 6, due: 10), command));
        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("timer", seenAt: 9, seenOrder: 4, due: 11), command));
    }

    [Fact]
    public void An_error_made_up_for_an_exhausted_ticket_is_placed_by_when_it_was_first_seen_and_not_by_the_ticket_row()
    {
        var command = Row(Kinds.Suspend, seq: 2, seenAt: 10, seenOrder: 5);
        var error = Row(Kinds.JobFinished, seq: 1, seenAt: 10, seenOrder: 6);
        error.Original = new Message("job-1", new InstanceRef(Workflow), Kinds.Job);

        Assert.False(InputOrder.BeforeRecoveryControl(error, command));
    }

    [Fact]
    public void A_command_with_a_due_time_cuts_at_that_time_and_not_when_it_was_first_seen()
    {
        var command = Row(Kinds.Terminate, seq: 1, seenAt: 10, due: 100);

        Assert.True(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 50, seenOrder: 2), command));
        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 150, seenOrder: 2), command));
    }

    [Fact]
    public void Messages_that_are_not_both_rows_are_ordered_by_when_the_worker_first_saw_them()
    {
        var command = Row(Kinds.Suspend, seq: 1, seenAt: 10, seenOrder: 5);

        Assert.True(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 10, seenOrder: 4), command));
        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 10, seenOrder: 6), command));
        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 11, seenOrder: 4), command));
    }

    [Fact]
    public void A_job_result_is_placed_by_when_the_job_completed_and_not_by_its_older_ticket_row()
    {
        var command = Row(Kinds.Suspend, seq: 2, seenAt: 10, seenOrder: 5);
        var completedLater = Row(Kinds.JobFinished, seq: 1, seenAt: 1);
        (completedLater.CompletedAt, completedLater.CompletedOrder) = (11, 6);
        var completedEarlier = Row(Kinds.JobFinished, seq: 3, seenAt: 12);
        (completedEarlier.CompletedAt, completedEarlier.CompletedOrder) = (9, 4);

        Assert.False(InputOrder.BeforeRecoveryControl(completedLater, command));
        Assert.True(InputOrder.BeforeRecoveryControl(completedEarlier, command));
    }

    [Fact]
    public void A_job_that_completed_at_the_very_moment_of_the_cut_is_placed_by_which_the_worker_saw_first()
    {
        var command = Row(Kinds.Suspend, seq: 2, seenAt: 10, seenOrder: 5);
        Delivery CompletedAtTheCut(long order)
        {
            var result = Row(Kinds.JobFinished, seq: 1, seenAt: 1);
            (result.CompletedAt, result.CompletedOrder) = (10, order);
            return result;
        }

        Assert.True(InputOrder.BeforeRecoveryControl(CompletedAtTheCut(order: 4), command));
        Assert.False(InputOrder.BeforeRecoveryControl(CompletedAtTheCut(order: 6), command));
    }

    [Fact]
    public void A_job_result_the_workflow_handed_back_is_always_before_the_command()
    {
        var command = Row(Kinds.Suspend, seq: 1, seenAt: 10);
        var handedBack = Row(Kinds.JobFinished, seq: 9, seenAt: 99, change: message => message with { FoundationHeldJobResult = true });

        Assert.True(InputOrder.BeforeRecoveryControl(handedBack, command));
    }

    [Fact]
    public void Without_a_command_every_message_is_in_front_and_a_command_is_never_in_front_of_another()
    {
        var suspend = Row(Kinds.Suspend, seq: 2, seenAt: 10);
        var terminate = Row(Kinds.Terminate, seq: 1, seenAt: 10);

        Assert.True(InputOrder.BeforeRecoveryControl(Row("note", seq: 9, seenAt: 99), control: null));
        Assert.False(InputOrder.BeforeRecoveryControl(terminate, suspend));
    }

    [Fact]
    public void The_inputs_a_recovery_released_come_first_in_the_order_of_their_rows()
    {
        var slot = Recovering();
        var release = InputOrder.RecoveryRelease(slot.Row)!.Value;
        var second = Row("b", seq: 7, seenAt: 1, releasedBy: release);
        var first = Row("a", seq: 5, seenAt: 1, releasedBy: release);
        var arrivedSince = Row("c", seq: 1, seenAt: 1);
        var arrivedLater = Row("d", seq: 2, seenAt: 1);
        List<Delivery> inputs = [arrivedLater, second, arrivedSince, first];

        inputs.Sort((left, right) => InputOrder.CompareRecoveryInputs(left, right, slot));

        Assert.Equal([first, second, arrivedSince, arrivedLater], inputs);
    }

    [Fact]
    public void A_job_ticket_the_recovery_released_is_engine_work_and_not_one_of_its_inputs()
    {
        var slot = Recovering();
        var release = InputOrder.RecoveryRelease(slot.Row)!.Value;

        Assert.True(InputOrder.CohortInput(Row("note", seq: 1, seenAt: 1, releasedBy: release), slot));
        Assert.False(InputOrder.CohortInput(Row(Kinds.Job, seq: 2, seenAt: 1, releasedBy: release), slot));
    }

    [Fact]
    public void A_recovering_workflow_takes_only_the_released_inputs_and_commands()
    {
        var slot = Recovering();
        var release = InputOrder.RecoveryRelease(slot.Row)!.Value;

        Assert.False(InputOrder.WithheldByDrain(Row("a", seq: 1, seenAt: 1, releasedBy: release), slot));
        Assert.True(InputOrder.WithheldByDrain(Row("new", seq: 2, seenAt: 1), slot));
        Assert.True(InputOrder.WithheldByDrain(Row("old", seq: 3, seenAt: 1, releasedBy: release with { Generation = release.Generation - 1 }), slot));
        Assert.False(InputOrder.WithheldByDrain(Row(Kinds.Terminate, seq: 4, seenAt: 1), slot));
    }

    [Fact]
    public void A_recovering_workflow_that_is_not_running_takes_commands_only()
    {
        var slot = Recovering(InstanceStatus.Faulted);
        var release = InputOrder.RecoveryRelease(slot.Row)!.Value;

        Assert.True(InputOrder.WithheldByDrain(Row("a", seq: 1, seenAt: 1, releasedBy: release), slot));
        Assert.False(InputOrder.WithheldByDrain(Row(Kinds.Terminate, seq: 2, seenAt: 1), slot));
    }

    [Fact]
    public void While_a_park_is_cleared_only_what_an_earlier_park_of_the_same_run_released_waits()
    {
        var slot = new Slot
        {
            Row = Stored(InstanceStatus.Faulted) with { ParkResolutionGeneration = 4, ParkDiscard = new("clear", null, 0, 1, new InboxKey("clear")) }
        };

        Assert.True(InputOrder.WithheldByDrain(Row("old", seq: 1, seenAt: 1, releasedBy: new ParkRelease(Creation: 2, Generation: 3)), slot));
        Assert.False(InputOrder.WithheldByDrain(Row("this-park", seq: 1, seenAt: 1, releasedBy: new ParkRelease(Creation: 2, Generation: 4)), slot));
        Assert.False(InputOrder.WithheldByDrain(Row("other-run", seq: 2, seenAt: 1, releasedBy: new ParkRelease(Creation: 1, Generation: 3)), slot));
        Assert.False(InputOrder.WithheldByDrain(Row("new", seq: 3, seenAt: 1), slot));
    }

    [Fact]
    public void A_workflow_without_a_park_in_progress_withholds_nothing_and_has_no_released_inputs()
    {
        var slot = new Slot { Row = Stored(InstanceStatus.Running) with { ParkResolutionGeneration = 5 } };
        var leftover = Row("a", seq: 1, seenAt: 1, releasedBy: new ParkRelease(Creation: 2, Generation: 4));

        Assert.Null(InputOrder.RecoveryRelease(slot.Row));
        Assert.False(InputOrder.CohortInput(leftover, slot));
        Assert.False(InputOrder.WithheldByDrain(leftover, slot));
    }

    [Fact]
    public void After_a_recovery_has_finished_its_remaining_inputs_are_still_the_released_ones()
    {
        var release = new ParkRelease(Creation: 2, Generation: 4);
        var slot = new Slot { Row = Stored(InstanceStatus.Running) with { ParkResolutionGeneration = 4, ParkCohort = release } };

        Assert.Equal(release, InputOrder.RecoveryRelease(slot.Row));
        Assert.True(InputOrder.CohortInput(Row("a", seq: 1, seenAt: 1, releasedBy: release), slot));
        Assert.False(InputOrder.WithheldByDrain(Row("new", seq: 2, seenAt: 1), slot));
    }

    [Fact]
    public void A_workflow_whose_row_is_only_the_record_of_an_ended_run_withholds_nothing()
    {
        var slot = Recovering();
        slot.Row = slot.Row! with { Retired = true };

        Assert.False(InputOrder.WithheldByDrain(Row("new", seq: 1, seenAt: 1), slot));
    }

    /// <summary>A workflow in its second run that recovers from its fourth park.</summary>
    private static Slot Recovering(InstanceStatus status = InstanceStatus.Running) => new()
    {
        Row = Stored(status) with
        {
            ParkResolutionGeneration = 4,
            ParkRecovery = new("recover", default, null, 1, new InboxKey("recover"))
        }
    };

    private static InstanceRow Stored(InstanceStatus status) =>
        new(Workflow, "order", "order-v1", status, "{}", Revision: 1, Parent: null, Creation: 2);

    /// <summary>A message that is a row in the inbox table.</summary>
    private static Delivery Row(string kind, long seq, long seenAt, long seenOrder = 1, long? due = null, ParkRelease? releasedBy = null,
        Func<Message, Message>? change = null)
    {
        var message = new Message($"{kind}-{seq}", new InstanceRef(Workflow), kind, Due: due);
        return new(change?.Invoke(message) ?? message, seq) { Durable = true, ObservedAt = seenAt, ObservedOrder = seenOrder, ReleasedBy = releasedBy };
    }

    /// <summary>A message the worker holds in memory and has not written.</summary>
    private static Delivery InMemory(string kind, long seenAt, long seenOrder, long? due = null) =>
        new(new Message($"{kind}-{seenOrder}", new InstanceRef(Workflow), kind, Due: due), seenOrder) { ObservedAt = seenAt, ObservedOrder = seenOrder };
}
