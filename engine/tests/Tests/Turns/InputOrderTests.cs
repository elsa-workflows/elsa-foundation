using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Turns;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Turns;

public sealed class InputOrderTests
{
    private const string Workflow = "orders/1";

    [Fact]
    public void Of_the_commands_that_are_due_the_one_that_became_due_first_cuts_the_inbox()
    {
        var later = Row(Kinds.Terminate, seq: 1, seenAt: 1, seenOrder: 1, due: 9);
        var earlier = Row(Kinds.Suspend, seq: 2, seenAt: 1, seenOrder: 2, due: 5);

        Assert.Same(earlier, InputOrder.EarliestCommand([later, earlier]));
        Assert.Same(earlier, InputOrder.EarliestCommand([earlier, later]));
    }

    [Fact]
    public void A_command_without_a_due_time_became_due_when_the_worker_first_saw_it()
    {
        var seenLater = Row(Kinds.Terminate, seq: 1, seenAt: 7, seenOrder: 2);
        var dueEarlier = Row(Kinds.Suspend, seq: 2, seenAt: 1, seenOrder: 1, due: 5);

        Assert.Same(dueEarlier, InputOrder.EarliestCommand([seenLater, dueEarlier]));
    }

    [Fact]
    public void A_command_row_that_was_due_before_the_worker_saw_it_cuts_before_a_command_the_worker_saw_earlier()
    {
        var inMemory = InMemory(Kinds.Suspend, seenAt: 9, seenOrder: 1);
        var polledLate = Row(Kinds.Terminate, seq: 1, seenAt: 12, seenOrder: 2, due: 5);

        Assert.Same(polledLate, InputOrder.EarliestCommand([inMemory, polledLate]));
        Assert.Same(polledLate, InputOrder.EarliestCommand([polledLate, inMemory]));
    }

    [Fact]
    public void Of_two_command_rows_due_at_the_same_moment_the_one_written_first_cuts_the_inbox()
    {
        var writtenSecond = Row(Kinds.Terminate, seq: 2, seenAt: 5, seenOrder: 1);
        var writtenFirst = Row(Kinds.Suspend, seq: 1, seenAt: 5, seenOrder: 2);

        Assert.Same(writtenFirst, InputOrder.EarliestCommand([writtenSecond, writtenFirst]));
        Assert.Same(writtenFirst, InputOrder.EarliestCommand([writtenFirst, writtenSecond]));
    }

    [Fact]
    public void Of_two_commands_in_memory_due_at_the_same_moment_the_one_the_worker_saw_first_cuts_the_inbox()
    {
        var seenSecond = InMemory(Kinds.Terminate, seenAt: 5, seenOrder: 2);
        var seenFirst = InMemory(Kinds.Suspend, seenAt: 5, seenOrder: 1);

        Assert.Same(seenFirst, InputOrder.EarliestCommand([seenSecond, seenFirst]));
        Assert.Same(seenFirst, InputOrder.EarliestCommand([seenFirst, seenSecond]));
    }

    [Fact]
    public void A_command_row_and_a_command_in_memory_due_at_the_same_moment_go_by_which_the_worker_saw_first()
    {
        var row = Row(Kinds.Terminate, seq: 1, seenAt: 5, seenOrder: 2);
        var seenBeforeTheRow = InMemory(Kinds.Suspend, seenAt: 5, seenOrder: 1);
        var seenAfterTheRow = InMemory(Kinds.Suspend, seenAt: 5, seenOrder: 3);

        Assert.Same(seenBeforeTheRow, InputOrder.EarliestCommand([row, seenBeforeTheRow]));
        Assert.Same(row, InputOrder.EarliestCommand([row, seenAfterTheRow]));
    }

    [Fact]
    public void Without_a_command_that_is_due_nothing_cuts_the_inbox()
    {
        Assert.Null(InputOrder.EarliestCommand([]));
    }

    [Fact]
    public void Of_two_rows_seen_at_the_same_moment_the_one_written_first_is_first()
    {
        var command = Row(Kinds.Suspend, seq: 2, seenAt: 10);

        Assert.True(InputOrder.BeforeRecoveryControl(Row("note", seq: 1, seenAt: 10, seenOrder: 2), command));
        Assert.False(InputOrder.BeforeRecoveryControl(Row("note", seq: 3, seenAt: 10, seenOrder: 2), command));
    }

    [Fact]
    public void A_row_written_before_the_command_is_before_it_even_if_the_worker_saw_it_later()
    {
        var command = Row(Kinds.Suspend, seq: 2, seenAt: 10, seenOrder: 1);

        Assert.True(InputOrder.BeforeRecoveryControl(Row("note", seq: 1, seenAt: 20, seenOrder: 2), command));
    }

    [Fact]
    public void A_command_that_exists_in_memory_only_has_no_row_to_compare_so_what_the_worker_saw_first_is_first()
    {
        var command = InMemory(Kinds.Suspend, seenAt: 10, seenOrder: 5);

        Assert.False(InputOrder.BeforeRecoveryControl(Row("note", seq: 1, seenAt: 10, seenOrder: 6), command));
        Assert.True(InputOrder.BeforeRecoveryControl(Row("note", seq: 9, seenAt: 10, seenOrder: 4), command));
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
    public void A_timer_in_memory_is_before_a_delayed_command_if_it_is_due_before_the_cut_even_when_it_was_seen_later()
    {
        var command = Row(Kinds.Suspend, seq: 1, seenAt: 1, seenOrder: 5, due: 10);

        Assert.True(InputOrder.BeforeRecoveryControl(InMemory("timer", seenAt: 9, seenOrder: 6, due: 8), command));
        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("timer", seenAt: 9, seenOrder: 6, due: 11), command));
    }

    [Fact]
    public void A_timer_in_memory_that_is_due_at_the_very_moment_of_the_cut_is_placed_by_which_the_worker_saw_first()
    {
        var command = Row(Kinds.Suspend, seq: 1, seenAt: 1, seenOrder: 5, due: 10);

        Assert.True(InputOrder.BeforeRecoveryControl(InMemory("timer", seenAt: 1, seenOrder: 4, due: 10), command));
        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("timer", seenAt: 9, seenOrder: 6, due: 10), command));
    }

    [Fact]
    public void A_command_with_a_due_time_cuts_at_that_time_and_not_when_it_was_first_seen()
    {
        var command = Row(Kinds.Terminate, seq: 2, seenAt: 10, seenOrder: 1, due: 100);
        var jobCompletedBeforeTheCut = Row(Kinds.JobFinished, seq: 3, seenAt: 20, seenOrder: 2);
        (jobCompletedBeforeTheCut.CompletedAt, jobCompletedBeforeTheCut.CompletedOrder) = (50, 3);

        Assert.True(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 50, seenOrder: 2), command));
        Assert.True(InputOrder.BeforeRecoveryControl(Row("timer", seq: 1, seenAt: 10, due: 50), command));
        Assert.True(InputOrder.BeforeRecoveryControl(jobCompletedBeforeTheCut, command));
        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 150, seenOrder: 2), command));
    }

    [Fact]
    public void A_command_cuts_at_its_due_time_even_if_the_worker_first_saw_it_later()
    {
        var polledLate = Row(Kinds.Terminate, seq: 1, seenAt: 10, seenOrder: 2, due: 5);

        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 7, seenOrder: 1), polledLate));
    }

    [Fact]
    public void Messages_that_are_not_both_rows_and_were_seen_at_the_moment_of_the_cut_go_by_which_the_worker_saw_first()
    {
        var command = Row(Kinds.Suspend, seq: 1, seenAt: 10, seenOrder: 5);

        Assert.True(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 10, seenOrder: 4), command));
        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 10, seenOrder: 6), command));
    }

    [Fact]
    public void A_message_in_memory_that_the_worker_first_saw_after_the_cut_is_behind_the_command()
    {
        var command = Row(Kinds.Suspend, seq: 1, seenAt: 1, seenOrder: 5, due: 10);

        Assert.False(InputOrder.BeforeRecoveryControl(InMemory("note", seenAt: 11, seenOrder: 6), command));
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
    public void When_no_command_cuts_the_inbox_every_message_is_in_front_and_so_is_a_command()
    {
        Assert.True(InputOrder.BeforeRecoveryControl(Row("note", seq: 9, seenAt: 99), control: null));
        Assert.True(InputOrder.BeforeRecoveryControl(Row(Kinds.Suspend, seq: 9, seenAt: 99), control: null));
    }

    [Fact]
    public void A_command_is_never_in_front_of_the_command_that_cuts_the_inbox()
    {
        var suspend = Row(Kinds.Suspend, seq: 2, seenAt: 10);
        var terminate = Row(Kinds.Terminate, seq: 1, seenAt: 10);

        Assert.False(InputOrder.BeforeRecoveryControl(terminate, suspend));
    }

    [Fact]
    public void The_release_of_an_open_recovery_is_named_by_its_run_and_its_count_of_park_resolutions()
    {
        Assert.Equal(new ParkRelease(Creation: 2, Generation: 4), InputOrder.RecoveryRelease(Recovering().Row));
    }

    [Fact]
    public void The_inputs_a_recovery_released_are_taken_in_the_order_of_their_rows()
    {
        var slot = Recovering();
        var first = Row("z", seq: 5, seenAt: 1, seenOrder: 3, releasedBy: Release);
        var second = Row("a", seq: 7, seenAt: 1, seenOrder: 2, releasedBy: Release);
        var jobCompletedHere = Row(Kinds.JobFinished, seq: 9, seenAt: 1, seenOrder: 1, releasedBy: Release);
        jobCompletedHere.CompletedOrder = 1;        // in inbox order a job that completed here is first
        List<Delivery> inputs = [jobCompletedHere, second, first];

        inputs.Sort((left, right) => InputOrder.CompareRecoveryInputs(left, right, slot));

        Assert.Equal([first, second, jobCompletedHere], inputs);
    }

    [Fact]
    public void After_a_recovery_has_finished_what_arrived_since_comes_after_the_released_inputs_in_inbox_order()
    {
        var slot = Recovered();
        var released = Row("a", seq: 9, seenAt: 1, releasedBy: Release);
        var arrived = Row("b", seq: 1, seenAt: 1);
        var arrivedLater = Row("c", seq: 3, seenAt: 1);
        var jobCompletedHere = Row(Kinds.JobFinished, seq: 2, seenAt: 1);
        jobCompletedHere.CompletedOrder = 1;        // in inbox order a job that completed here is first
        List<Delivery> inputs = [arrivedLater, released, arrived, jobCompletedHere];

        inputs.Sort((left, right) => InputOrder.CompareRecoveryInputs(left, right, slot));

        Assert.Equal([released, jobCompletedHere, arrived, arrivedLater], inputs);
    }

    [Fact]
    public void A_message_that_an_earlier_resolution_released_is_not_an_input_of_this_recovery()
    {
        var earlierResolution = Release with { Generation = 3 };

        Assert.False(InputOrder.CohortInput(Row("old", seq: 1, seenAt: 1, releasedBy: earlierResolution), Recovering()));
    }

    [Fact]
    public void A_job_ticket_the_recovery_released_is_engine_work_and_not_one_of_its_inputs()
    {
        var slot = Recovering();

        Assert.True(InputOrder.CohortInput(Row("note", seq: 1, seenAt: 1, releasedBy: Release), slot));
        Assert.False(InputOrder.CohortInput(Row(Kinds.Job, seq: 2, seenAt: 1, releasedBy: Release), slot));
    }

    [Fact]
    public void A_recovering_workflow_takes_only_the_released_inputs_and_commands()
    {
        var slot = Recovering();

        Assert.False(InputOrder.WithheldByDrain(Row("a", seq: 1, seenAt: 1, releasedBy: Release), slot));
        Assert.True(InputOrder.WithheldByDrain(Row("new", seq: 2, seenAt: 1), slot));
        Assert.True(InputOrder.WithheldByDrain(Row("old", seq: 3, seenAt: 1, releasedBy: Release with { Generation = 3 }), slot));
        Assert.False(InputOrder.WithheldByDrain(Row(Kinds.Terminate, seq: 4, seenAt: 1), slot));
    }

    [Fact]
    public void A_job_ticket_that_the_recovery_released_does_not_wait_although_it_is_not_an_input()
    {
        Assert.False(InputOrder.WithheldByDrain(Row(Kinds.Job, seq: 1, seenAt: 1, releasedBy: Release), Recovering()));
    }

    [Fact]
    public void A_recovering_workflow_that_is_not_running_takes_commands_only()
    {
        var slot = Recovering(InstanceStatus.Faulted);

        Assert.True(InputOrder.WithheldByDrain(Row("a", seq: 1, seenAt: 1, releasedBy: Release), slot));
        Assert.False(InputOrder.WithheldByDrain(Row(Kinds.Terminate, seq: 2, seenAt: 1), slot));
    }

    [Fact]
    public void While_a_park_is_cleared_only_what_an_earlier_resolution_in_the_same_run_released_waits()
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
    public void A_workflow_without_a_park_in_progress_withholds_nothing()
    {
        var slot = new Slot { Row = Stored(InstanceStatus.Running) with { ParkResolutionGeneration = 5 } };

        Assert.False(InputOrder.WithheldByDrain(Row("a", seq: 1, seenAt: 1, releasedBy: Release), slot));
    }

    [Fact]
    public void A_workflow_without_a_park_in_progress_has_no_released_inputs()
    {
        var slot = new Slot { Row = Stored(InstanceStatus.Running) with { ParkResolutionGeneration = 5 } };

        Assert.Null(InputOrder.RecoveryRelease(slot.Row));
        Assert.False(InputOrder.CohortInput(Row("leftover", seq: 1, seenAt: 1, releasedBy: Release), slot));
        Assert.False(InputOrder.CohortInput(Row("new", seq: 2, seenAt: 1), slot));
    }

    [Fact]
    public void After_a_recovery_has_finished_its_remaining_inputs_are_still_the_released_ones()
    {
        var slot = Recovered();

        Assert.Equal(Release, InputOrder.RecoveryRelease(slot.Row));
        Assert.True(InputOrder.CohortInput(Row("a", seq: 1, seenAt: 1, releasedBy: Release), slot));
    }

    [Fact]
    public void After_a_recovery_has_finished_what_arrived_since_no_longer_waits()
    {
        var slot = Recovered();

        Assert.False(InputOrder.WithheldByDrain(Row("new", seq: 2, seenAt: 1), slot));
    }

    /// <summary>What the fourth resolution of a park in a workflow's second run released, as <see cref="Recovering"/> has it.</summary>
    private static readonly ParkRelease Release = new(Creation: 2, Generation: 4);

    /// <summary>The same workflow after that recovery has finished, while released inputs are still to be taken.</summary>
    private static Slot Recovered() => new() { Row = Stored(InstanceStatus.Running) with { ParkResolutionGeneration = 4, ParkCohort = Release } };

    /// <summary>A workflow in its second run whose open recovery is the fourth resolution of a park.</summary>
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
