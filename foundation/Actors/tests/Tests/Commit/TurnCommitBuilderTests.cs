using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;
using Elsa.Actors.Commit;
using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;
using Xunit;

namespace Elsa.Actors.Tests.Commit;

public sealed class TurnCommitBuilderTests
{
    private const string Workflow = "orders/1";
    private readonly Dictionary<InboxKey, Delivery> _held = [];

    [Fact]
    public void Of_the_messages_a_turn_consumed_only_the_rows_are_deleted()
    {
        var row = Row("paid");
        var inMemory = InMemory("shipped");
        var turn = new TurnOutcome(Workflow) { Consumed = [row, inMemory] };

        var commit = Build(turn);

        Assert.Equal([row.Message.InboxKey], commit.Consumed);
        Assert.Empty(commit.Done);
    }

    [Fact]
    public void A_consumed_row_that_must_stay_for_a_while_is_marked_done_instead_of_deleted()
    {
        var kept = Row("paid", message => message with { KeepUntil = 60_000 });
        var turn = new TurnOutcome(Workflow) { Consumed = [kept] };

        var commit = Build(turn);

        Assert.Empty(commit.Consumed);
        Assert.Equal([kept.Message.InboxKey], commit.Done);
    }

    [Fact]
    public void A_cancelled_message_is_deleted_unless_it_is_known_to_exist_in_memory_only()
    {
        var written = Row("timer-1");
        var inMemory = InMemory("timer-2");
        var unknown = new InboxKey("timer-3");     // not held here: it may be a row that a poll has not read yet
        var turn = new TurnOutcome(Workflow) { Cancelled = [written.Message.InboxKey, inMemory.Message.InboxKey, unknown] };

        var commit = Build(turn);

        Assert.Equal([written.Message.InboxKey, unknown], commit.Consumed);
    }

    [Fact]
    public void A_message_the_turn_recalled_from_itself_is_not_deleted_as_a_cancelled_row()
    {
        var recalled = new InboxKey("timer-1");
        var turn = new TurnOutcome(Workflow) { Cancelled = [recalled], FoundationSelfRecalls = new HashSet<InboxKey> { recalled } };

        Assert.Empty(Build(turn).Consumed);
    }

    [Fact]
    public void A_message_the_turn_keeps_in_memory_is_not_written()
    {
        var written = Send("invoice");
        var inMemory = Send("short-timer");
        var turn = new TurnOutcome(Workflow) { Sent = [written, inMemory], Volatile = [inMemory.InboxKey] };

        var commit = Build(turn);

        Assert.Equal([written], commit.Sent);
    }

    [Fact]
    public void A_row_the_turn_handed_back_is_recorded_as_held()
    {
        var row = Row("approval");
        var inMemory = InMemory("reminder");
        var turn = new TurnOutcome(Workflow) { Held = [row, inMemory] };

        var commit = Build(turn);

        Assert.Equal([row.Message.InboxKey], commit.Held);
        Assert.Empty(commit.Consumed);
    }

    [Fact]
    public void There_is_one_commit_per_turn_in_the_order_given()
    {
        var commits = new TurnCommitBuilder(new PlainType(), Flaw.None)
            .Build([new TurnOutcome("orders/2"), new TurnOutcome("orders/1")], _ => null, _held);

        Assert.Equal(["orders/2", "orders/1"], commits.Select(commit => commit.Instance));
    }

    [Fact]
    public void The_row_a_turn_wrote_and_the_revision_it_expects_are_written_as_they_are()
    {
        var row = Stored();
        var turn = new TurnOutcome(Workflow) { Row = row, Expected = 4 };

        var commit = Build(turn);

        Assert.Same(row, commit.Row);
        Assert.Equal((4L, false, false), (commit.Expected, commit.Delete, commit.OpensPark));
    }

    [Fact]
    public void A_turn_that_deletes_its_workflow_says_so_in_what_it_writes()
    {
        Assert.True(Build(new TurnOutcome(Workflow) { Expected = 4, Delete = true }).Delete);
    }

    [Fact]
    public void A_turn_that_opens_a_park_says_so_in_what_it_writes()
    {
        Assert.True(Build(new TurnOutcome(Workflow) { Row = Parked(Stored()), Expected = 4, OpensPark = true }).OpensPark);
    }

    [Fact]
    public void The_waits_a_turn_added_and_the_waits_it_removed_are_written_as_such()
    {
        var added = new SubscriptionRow("order-paid", Workflow, "wait-1");
        var removed = new SubscriptionRow("order-shipped", Workflow, "wait-2");
        var turn = new TurnOutcome(Workflow) { Subscribed = [added], Unsubscribed = [removed] };

        var commit = Build(turn);

        Assert.Equal([added], commit.Subscribed);
        Assert.Equal([removed], commit.Unsubscribed);
    }

    // What a turn that parks its workflow keeps

    [Fact]
    public void A_turn_that_parks_its_workflow_marks_the_rows_it_consumed_done_and_keeps_them_as_consumed()
    {
        var input = Row("paid", message => message with { TargetCreation = 3 });
        var turn = new TurnOutcome(Workflow)
        {
            Row = Parked(Stored(creation: 3)), Consumed = [input], FoundationKeep = ParkKeepReason.Consumed, OpensPark = true
        };

        var commit = Build(turn);

        Assert.Equal([input.Message.InboxKey], commit.Done);
        Assert.Empty(commit.Consumed);
        Assert.Equal([KeyValuePair.Create(input.Message.InboxKey, ParkKeepReason.Consumed)], commit.FoundationKept!);
    }

    [Fact]
    public void A_message_that_arrives_at_a_parked_workflow_is_kept_as_arrived()
    {
        var input = Row("paid", message => message with { TargetCreation = 3 });
        var turn = new TurnOutcome(Workflow) { Row = Parked(Stored(creation: 3)), Consumed = [input], FoundationKeep = ParkKeepReason.Arrived };

        Assert.Equal([KeyValuePair.Create(input.Message.InboxKey, ParkKeepReason.Arrived)], Build(turn).FoundationKept!);
    }

    [Fact]
    public void A_turn_that_does_not_park_keeps_nothing()
    {
        var input = Row("paid");
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Consumed = [input] };

        var commit = Build(turn);

        Assert.Null(commit.FoundationKept);
        Assert.Equal([input.Message.InboxKey], commit.Consumed);
    }

    [Fact]
    public void A_parking_turn_keeps_only_rows_that_were_addressed_to_this_run_by_the_name_of_its_row()
    {
        var forAnEarlierRun = Row("late", message => message with { TargetCreation = 2 });
        var addressedByAnotherName = Row("stray", message => message with { Target = new InstanceRef("ORDERS/1"), TargetCreation = 3 });
        var turn = new TurnOutcome(Workflow)
        {
            Row = Parked(Stored(creation: 3)), Consumed = [forAnEarlierRun, addressedByAnotherName], FoundationKeep = ParkKeepReason.Consumed
        };

        var commit = Build(turn);

        Assert.Empty(commit.FoundationKept!);
        Assert.Equal([forAnEarlierRun.Message.InboxKey, addressedByAnotherName.Message.InboxKey], commit.Consumed);
    }

    [Fact]
    public void A_parking_turn_cannot_keep_a_message_that_exists_in_memory_only()
    {
        var inMemory = InMemory("reminder", message => message with { TargetCreation = 3 });
        var turn = new TurnOutcome(Workflow) { Row = Parked(Stored(creation: 3)), Consumed = [inMemory], FoundationKeep = ParkKeepReason.Consumed };

        Assert.Empty(Build(turn).FoundationKept!);
    }

    // Messages a workflow handed back, and what releases them

    [Fact]
    public void A_single_input_that_revisits_held_messages_releases_the_held_rows_that_came_before_it()
    {
        var slot = new Slot();
        var before = Held(slot, "question-1", seq: 1);
        Held(slot, "in-a-turn", seq: 2).Taken = true;
        Held(slot, "in-memory", seq: 3).Durable = false;
        Waiting(slot, "not-handed-back", seq: 4);
        var stimulus = Row("answer", seq: 5);
        Held(slot, "question-2", seq: 6);
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Slot = slot, Consumed = [stimulus] };

        Assert.Equal([before.Message.InboxKey], Build(turn, new RevisitingType()).FoundationReleasedHolds);
    }

    [Fact]
    public void A_type_that_takes_no_engine_commands_releases_no_held_rows()
    {
        var slot = new Slot();
        Held(slot, "question-1", seq: 1);
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Slot = slot, Consumed = [Row("answer", seq: 2)] };

        Assert.Null(Build(turn, new RevisitingType(takesCommands: false)).FoundationReleasedHolds);
    }

    [Fact]
    public void An_input_that_does_not_make_the_workflow_look_again_releases_no_held_rows()
    {
        var slot = new Slot();
        Held(slot, "question-1", seq: 1);
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Slot = slot, Consumed = [Row("answer", seq: 2)] };

        Assert.Null(Build(turn, new RevisitingType(revisits: false)).FoundationReleasedHolds);
    }

    [Fact]
    public void A_turn_that_took_several_inputs_releases_no_held_rows()
    {
        var slot = new Slot();
        Held(slot, "question-1", seq: 1);
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Slot = slot, Consumed = [Row("answer", seq: 2), Row("another", seq: 3)] };

        Assert.Null(Build(turn, new RevisitingType()).FoundationReleasedHolds);
    }

    [Fact]
    public void A_held_row_that_the_turn_also_deletes_is_not_released()
    {
        var slot = new Slot();
        var cancelled = Held(slot, "question-1", seq: 1);
        var released = Held(slot, "question-2", seq: 2);
        var turn = new TurnOutcome(Workflow)
        {
            Row = Stored(), Slot = slot, Consumed = [Row("answer", seq: 3)], Cancelled = [cancelled.Message.InboxKey]
        };

        var commit = Build(turn, new RevisitingType());

        Assert.Contains(cancelled.Message.InboxKey, commit.Consumed);
        Assert.Equal([released.Message.InboxKey], commit.FoundationReleasedHolds);
    }

    [Fact]
    public void A_job_result_the_turn_handed_back_replaces_its_ticket_row_with_a_result_row()
    {
        var ticket = Completed("job-1", durable: true);
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Held = [ticket] };
        var result = HandBackResult(turn, ticket);

        var commit = Build(turn, new RevisitingType());

        Assert.Equal([ticket.Message.InboxKey], commit.Consumed);
        Assert.Empty(commit.Held!);
        Assert.Equal([result], commit.Sent);
        Assert.Equal([result.InboxKey], commit.FoundationHeldPromotions);
    }

    [Fact]
    public void A_handed_back_job_result_whose_ticket_was_never_written_has_no_ticket_row_to_delete()
    {
        var ticket = Completed("job-1", durable: false);
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Held = [ticket] };
        HandBackResult(turn, ticket);

        Assert.Empty(Build(turn, new RevisitingType()).Consumed);
    }

    // A workflow whose start was handed over in memory

    [Fact]
    public void Messages_that_a_workflow_started_in_memory_handed_back_become_rows_with_its_first_write()
    {
        var handedBack = InMemory("reminder");
        var turn = new TurnOutcome(Workflow) { Row = Born(Send("start")), Held = [handedBack], Sent = [handedBack.Message] };

        var commit = Build(turn);

        Assert.Equal([handedBack.Message], commit.Sent);
        Assert.Equal([handedBack.Message.InboxKey], commit.FoundationHeldPromotions);
    }

    [Fact]
    public void Messages_that_a_workflow_with_a_row_handed_back_stay_in_memory()
    {
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Held = [InMemory("reminder")] };

        Assert.Null(Build(turn).FoundationHeldPromotions);
    }

    [Fact]
    public void A_job_result_that_a_workflow_started_in_memory_handed_back_becomes_a_row_as_the_result_and_not_as_its_ticket()
    {
        var ticket = Completed("job-1", durable: false);
        var turn = new TurnOutcome(Workflow) { Row = Born(Send("start")), Held = [ticket] };
        var result = HandBackResult(turn, ticket);

        Assert.Equal([result.InboxKey], Build(turn, new RevisitingType()).FoundationHeldPromotions);
    }

    [Fact]
    public void A_start_handed_over_in_memory_carries_its_witness_with_the_first_write_of_its_workflow()
    {
        var start = Send("start");
        var witness = Witness(start);
        var turn = new TurnOutcome(Workflow) { Row = Born(start), Slot = new Slot(), Consumed = [new Delivery(start, 1)] };

        var commit = Build(turn, promotion: witness);

        Assert.Same(witness, commit.RootCreator);
        Assert.IsType<StartActor>(commit.Command);
    }

    [Fact]
    public void A_start_handed_over_in_memory_whose_first_turn_parks_writes_its_start_message_as_a_failed_input()
    {
        var start = Send("start");
        var witness = Witness(start);
        var turn = new TurnOutcome(Workflow) { Row = Parked(Born(start)), Slot = new Slot(), Consumed = [new Delivery(start, 1)], OpensPark = true };

        var commit = Build(turn, promotion: witness);

        Assert.Same(witness, commit.RootCreator);
        Assert.Null(InMemoryStart(commit)!.Checkpoint);
        Assert.Equal([new InlineParkInput(start, Failed: true)], InMemoryStart(commit)!.Inputs);
    }

    [Fact]
    public void A_first_turn_that_parks_while_another_message_waits_in_memory_is_written_the_ordinary_way()
    {
        var start = Send("start");
        var waiting = InMemory("timer");
        var turn = new TurnOutcome(Workflow)
        {
            Row = Parked(Born(start)), Slot = new Slot(), Consumed = [new Delivery(start, 1)], Sent = [waiting.Message], OpensPark = true
        };

        var commit = Build(turn, promotion: Witness(start));

        Assert.Null(Assert.IsType<ParkActor>(commit.Command).InMemoryStart);
        Assert.Equal([waiting.Message], commit.Sent);
    }

    [Fact]
    public void A_workflow_kept_in_memory_that_parks_writes_its_last_checkpoint_and_its_messages_in_inbox_order_instead_of_sending()
    {
        var start = Send("start");
        var checkpoint = Born(start);
        var waiting = InMemory("timer", seq: 1);
        var failed = InMemory("reply", seq: 2);
        var turn = new TurnOutcome(Workflow)
        {
            Row = Parked(checkpoint), Slot = InMemoryWorkflow(checkpoint), Consumed = [failed], Sent = [waiting.Message], OpensPark = true
        };

        var commit = Build(turn, promotion: Witness(start));

        Assert.Same(checkpoint, InMemoryStart(commit)!.Checkpoint);
        Assert.Equal([new InlineParkInput(waiting.Message, Failed: false), new InlineParkInput(failed.Message, Failed: true)], InMemoryStart(commit)!.Inputs);
        Assert.Empty(commit.Sent);
    }

    [Fact]
    public void A_park_that_consumed_the_result_of_a_job_is_written_the_ordinary_way()
    {
        var start = Send("start");
        var checkpoint = Born(start);
        var turn = new TurnOutcome(Workflow)
        {
            Row = Parked(checkpoint), Slot = InMemoryWorkflow(checkpoint), Consumed = [Completed("job-1", durable: false)], OpensPark = true
        };

        var park = Assert.IsType<ParkActor>(Build(turn, promotion: Witness(start)).Command);

        Assert.Null(park.InMemoryStart);
        Assert.Empty(park.Inputs);
    }

    [Fact]
    public void A_park_that_consumed_nothing_is_written_the_ordinary_way()
    {
        var start = Send("start");
        var checkpoint = Born(start);
        var waiting = InMemory("timer");
        var turn = new TurnOutcome(Workflow)
        {
            Row = Parked(checkpoint), Slot = InMemoryWorkflow(checkpoint), Consumed = [], Sent = [waiting.Message], OpensPark = true
        };

        var commit = Build(turn, promotion: Witness(start));

        Assert.Null(Assert.IsType<ParkActor>(commit.Command).InMemoryStart);
        Assert.Equal([waiting.Message], commit.Sent);
    }

    // A start that was read from the inbox

    [Fact]
    public void A_start_read_from_the_inbox_carries_its_witness_when_it_creates_the_workflow()
    {
        var polled = PolledStart(out var witness);

        Assert.Same(witness, Build(new TurnOutcome(Workflow) { Row = Stored(), Consumed = [polled] }).RootCreator);
    }

    [Fact]
    public void A_start_read_from_the_inbox_carries_no_witness_when_the_workflow_already_has_a_row()
    {
        var polled = PolledStart(out _);

        Assert.Null(Build(new TurnOutcome(Workflow) { Row = Stored(), Expected = 1, Consumed = [polled] }).RootCreator);
    }

    [Fact]
    public void A_start_read_from_the_inbox_carries_no_witness_when_its_first_turn_parks()
    {
        var polled = PolledStart(out _);

        Assert.Null(Build(new TurnOutcome(Workflow) { Row = Parked(Stored()), Consumed = [polled], OpensPark = true }).RootCreator);
    }

    // An event or a publication whose delivery failed for the last time

    [Fact]
    public void A_publication_that_failed_for_the_last_time_is_marked_done_instead_of_deleted()
    {
        var ticket = Row("publish");
        var turn = new TurnOutcome(Workflow)
        {
            Consumed = [ticket], FoundationPublicationSequence = 7, FoundationCatchUpFailed = new(ticket.Message.InboxKey, Attempts: 3, Limit: 3)
        };

        Assert.Equal([ticket.Message.InboxKey], Build(turn).Done);
    }

    [Fact]
    public void An_event_read_for_a_start_that_failed_for_the_last_time_is_marked_done_instead_of_deleted()
    {
        var ticket = Row("read", message => message with { ParkCatchUp = new("chain", 1, 1, Start: new("tenant", "order-created", "wait", Guid.Empty)) });
        var turn = new TurnOutcome(Workflow) { Consumed = [ticket], FoundationCatchUpFailed = new(ticket.Message.InboxKey, Attempts: 3, Limit: 3) };

        Assert.Equal([ticket.Message.InboxKey], Build(turn).Done);
    }

    [Fact]
    public void An_event_read_for_a_waiting_workflow_that_failed_for_the_last_time_is_deleted()
    {
        var ticket = Row("read", message => message with { ParkCatchUp = new("chain", 1, 1) });
        var turn = new TurnOutcome(Workflow) { Consumed = [ticket], FoundationCatchUpFailed = new(ticket.Message.InboxKey, Attempts: 3, Limit: 3) };

        Assert.Equal([ticket.Message.InboxKey], Build(turn).Consumed);
    }

    // A run that carries a dispatch header: the store settles more with its commit

    [Fact]
    public void A_run_with_a_dispatch_header_passes_on_the_job_it_completed_as_ticket_and_result()
    {
        var completion = Completed("job-1", durable: true);
        var turn = new TurnOutcome(Workflow) { Row = RootRun(), Consumed = [completion] };

        var passedOn = Build(turn).FoundationRootJobCompletion!;

        Assert.Equal(("job-1", Kinds.Job, Kinds.JobFinished), (passedOn.Original.Id, passedOn.Original.Kind, passedOn.Result.Kind));
        Assert.Null(passedOn.PublishedAt);
    }

    [Fact]
    public void A_turn_that_took_a_completed_job_together_with_another_input_passes_on_no_completed_job()
    {
        var turn = new TurnOutcome(Workflow) { Row = RootRun(), Consumed = [Completed("job-1", durable: true), Row("paid")] };

        Assert.Null(Build(turn).FoundationRootJobCompletion);
    }

    [Fact]
    public void A_run_without_a_dispatch_header_passes_on_no_completed_job()
    {
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Consumed = [Completed("job-1", durable: true)] };

        Assert.Null(Build(turn).FoundationRootJobCompletion);
    }

    [Fact]
    public void A_job_with_a_deadline_is_passed_on_with_the_time_it_completed_when_the_type_has_a_clock_for_such_jobs()
    {
        var completion = Completed("job-1", durable: true);
        (completion.JobDeadline, completion.CompletedAt) = (500, 42);
        var turn = new TurnOutcome(Workflow) { Row = RootRun(), Consumed = [completion] };

        Assert.Equal(42, Build(turn, new TimedJobType()).FoundationRootJobCompletion!.PublishedAt);
    }

    [Fact]
    public void A_job_with_a_deadline_is_not_passed_on_when_the_type_has_no_clock_for_such_jobs()
    {
        var completion = Completed("job-1", durable: true);
        (completion.JobDeadline, completion.CompletedAt) = (500, 42);
        var turn = new TurnOutcome(Workflow) { Row = RootRun(), Consumed = [completion] };

        Assert.Null(Build(turn).FoundationRootJobCompletion);
    }

    [Fact]
    public void A_command_that_ends_with_the_deletion_of_its_run_is_passed_on_when_the_turn_deletes_the_run()
    {
        var command = Row("terminate", message => message with { Kind = Kinds.Terminate, Operator = new(Selection: null) { RootThenDelete = true } });

        Assert.Same(command.Message, Build(new TurnOutcome(Workflow) { Consumed = [command], Delete = true }).Command!.Operator);
        Assert.Null(Build(new TurnOutcome(Workflow) { Row = Stored(), Consumed = [command] }).Command!.Operator);
    }

    [Fact]
    public void A_command_that_names_the_park_of_its_run_is_passed_on_when_the_turn_deletes_the_run()
    {
        var command = Row("delete", message => message with { Kind = Kinds.Delete, Operator = new(Selection: null) { RootParkMark = new(Revision: 7, At: 100) } });

        Assert.Same(command.Message, Build(new TurnOutcome(Workflow) { Consumed = [command], Delete = true }).Command!.Operator);
    }

    [Fact]
    public void The_first_turn_of_an_actor_is_committed_as_the_command_to_start_it()
    {
        var turn = new TurnOutcome(Workflow) { Row = RootRun(), Consumed = [Row("start")] };

        Assert.IsType<StartActor>(Build(turn).Command);
    }

    [Fact]
    public void A_later_turn_of_an_actor_is_committed_as_the_command_to_continue_it()
    {
        var turn = new TurnOutcome(Workflow) { Row = RootRun(), Expected = 7, Consumed = [Row("paid")] };

        Assert.IsType<ContinueActor>(Build(turn).Command);
    }

    [Theory]
    [InlineData(Kinds.Suspend)]
    [InlineData(Kinds.Resume)]
    [InlineData(Kinds.Terminate)]
    public void An_operators_command_to_an_actor_that_is_not_parked_is_committed_as_the_command_to_apply_it(string kind)
    {
        var asked = Row("asked", message => message with { Kind = kind, Operator = new(Selection: null) });
        var turn = new TurnOutcome(Workflow) { Row = RootRun(), Expected = 7, Consumed = [asked] };

        Assert.Same(asked.Message, Assert.IsType<ApplyOperatorCommand>(Build(turn).Command).Operator);
    }

    [Fact]
    public void An_operators_command_with_nothing_for_the_store_to_settle_is_committed_as_a_continuation()
    {
        var asked = Row("suspend", message => message with { Kind = Kinds.Suspend, Operator = new(Selection: null) });
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Expected = 7, Consumed = [asked] };

        Assert.IsType<ContinueActor>(Build(turn).Command);
    }

    [Fact]
    public void A_message_refused_without_a_turn_is_committed_as_the_command_to_refuse_it()
    {
        var start = Row("start");
        var turn = new TurnOutcome(Workflow) { Status = null, Consumed = [start], FoundationRootRefusedInput = start.Message };

        var command = Assert.IsType<RefuseInput>(Build(turn).Command);

        Assert.Same(start.Message, command.Refused);
    }

    [Fact]
    public void The_result_of_a_job_that_ended_while_its_actor_is_parked_is_committed_as_the_command_to_save_it()
    {
        var result = new ParkedRootJobCompletion(Revision: 3, new(Send("ticket"), Send("result")));
        var turn = new TurnOutcome(Workflow) { Status = InstanceStatus.Faulted, Revision = 3, FoundationParkedJob = result };

        var command = Assert.IsType<SaveParkedJobResult>(Build(turn).Command);

        Assert.Same(result, command.Result);
    }

    [Fact]
    public void A_deletion_is_committed_as_the_command_to_delete_the_actor_with_the_operators_message_that_asked_for_it()
    {
        var asked = Row("delete", message => message with { Kind = Kinds.Delete, Operator = new(Selection: null) { QualifiedTerminal = new(Revision: 7, At: 100) } });
        var turn = new TurnOutcome(Workflow) { Row = CreationProtocol.Retire(Stored()), Expected = 7, Consumed = [asked], Delete = true, Unsubscribe = true };

        var command = Assert.IsType<DeleteActor>(Build(turn).Command);

        Assert.Same(asked.Message, command.Operator);
    }

    [Fact]
    public void A_deletion_that_no_operator_message_asked_for_names_none()
    {
        var turn = new TurnOutcome(Workflow) { Row = CreationProtocol.Retire(Stored()), Expected = 7, Consumed = [Row("delete")], Delete = true };

        Assert.Null(Assert.IsType<DeleteActor>(Build(turn).Command).Operator);
    }

    [Fact]
    public void Messages_for_an_actor_that_has_ended_are_committed_as_the_command_to_settle_them()
    {
        var turn = new TurnOutcome(Workflow) { Status = null, Consumed = [Row("late")] };

        Assert.Null(Assert.IsType<SettleWithoutTurn>(Build(turn).Command).Operator);
    }

    [Fact]
    public void The_command_to_settle_names_the_operators_message_whose_caller_waits_for_an_answer()
    {
        var asked = Row("suspend", message => message with { Kind = Kinds.Suspend, Operator = new(Selection: null) { RootHeldReply = true } });
        var turn = new TurnOutcome(Workflow) { Status = null, Consumed = [asked] };

        Assert.Same(asked.Message, Assert.IsType<SettleWithoutTurn>(Build(turn).Command).Operator);
    }

    [Fact]
    public void A_step_that_delivers_a_kept_event_is_not_the_command_to_settle()
    {
        var ticket = Row("meet");
        var turn = new TurnOutcome(Workflow) { Status = null, Consumed = [ticket], FoundationCatchUpStep = ticket.Message.InboxKey };

        Assert.Null(Build(turn).Command);
    }

    [Fact]
    public void A_turn_that_failed_is_committed_as_the_command_to_park_the_actor_with_the_messages_it_keeps()
    {
        var input = Input("paid");
        var notForThisRun = Row("late");
        var turn = new TurnOutcome(Workflow)
        {
            Row = Parked(RootRun()), Consumed = [input, notForThisRun], OpensPark = true, FoundationKeep = ParkKeepReason.Consumed
        };

        var command = Assert.IsType<ParkActor>(Build(turn).Command);

        Assert.Equal([input.Message], command.Inputs);
        Assert.Equal((true, ParkKeepReason.Consumed), (command.Opens, command.Reason));
        Assert.Null(command.InMemoryStart);
    }

    [Fact]
    public void A_message_that_reaches_a_parked_actor_is_committed_as_the_command_to_park_it_with_that_message()
    {
        var input = Input("paid");
        var turn = new TurnOutcome(Workflow) { Row = Parked(RootRun()), Consumed = [input], FoundationKeep = ParkKeepReason.Arrived };

        var command = Assert.IsType<ParkActor>(Build(turn).Command);

        Assert.Equal([input.Message], command.Inputs);
        Assert.Equal((false, ParkKeepReason.Arrived), (command.Opens, command.Reason));
        AssertCovered(Build(turn));
    }

    [Fact]
    public void A_park_keeps_the_messages_of_the_turn_that_failed_and_gives_the_operators_commands_back()
    {
        var (input, asked) = (Input("paid"), ParkCommand(Kinds.Suspend));

        var command = Assert.IsType<ParkActor>(Build(Failed(input, asked)).Command);

        Assert.Equal([input.Message], command.Inputs);
        Assert.Equal([asked.Message], command.Returned);
    }

    [Fact]
    public void A_parked_actor_that_keeps_none_of_the_messages_of_its_turn_is_not_parked_again()
    {
        var notForThisRun = Row("late");
        var turn = new TurnOutcome(Workflow)
        {
            Row = Parked(RootRun()), Expected = 7, Consumed = [notForThisRun], FoundationKeep = ParkKeepReason.Consumed
        };

        Assert.IsType<ContinueActor>(Build(turn).Command);
    }

    [Fact]
    public void A_command_that_the_owner_decided_on_is_committed_as_it_is()
    {
        var asked = ParkCommand(Kinds.Recover);
        var decided = new RecoverParkedActor(asked.Message, revision: 7);
        var turn = new TurnOutcome(Workflow) { Row = RootRun(), Expected = 7, Consumed = [asked], Command = decided };

        Assert.Same(decided, Build(turn).Command);
    }

    [Fact]
    public void A_park_covers_the_turn_that_failed_and_nothing_more()
    {
        var input = Input("paid");

        var commit = Build(Failed(input, ParkCommand(Kinds.Suspend)));

        AssertCovered(commit);
        AssertNotCovered(commit with { Done = [input.Message.InboxKey] });
        AssertNotCovered(commit with { Sent = [Send("sent")] });
        AssertNotCovered(commit with { Delete = true });
    }

    [Fact]
    public void An_actor_that_ended_as_failed_does_not_park()
    {
        var turn = FailedAgain(Input("late"));
        var header = turn.Row!.FoundationDispatchHeader!;

        AssertCovered(Build(turn));
        AssertNotCovered(Build(turn) with { Row = turn.Row with { FoundationDispatchHeader = header with { Terminal = new(Revision: 1, At: 100) } } });
    }

    [Fact]
    public void A_parked_actor_does_not_keep_an_operators_command_whose_turn_failed()
    {
        AssertCovered(Build(FailedAgain(Input("paid"))));
        AssertNotCovered(Build(FailedAgain(ParkCommand(Kinds.Recover))));
    }

    [Fact]
    public void Only_a_park_that_opens_tells_the_parent()
    {
        Message[] notices = [new("notice", new("0/parent-1"), Kinds.ChildFinished)];

        AssertCovered(Build(Failed(Input("paid"))) with { FoundationRootChildSends = notices });
        AssertNotCovered(Build(FailedAgain(Input("paid"))) with { FoundationRootChildSends = notices });
    }

    [Fact]
    public void A_park_keeps_the_result_of_a_job_only_when_it_is_the_one_message_that_failed()
    {
        var result = Row("job-1", message => message with { Kind = Kinds.JobFinished, TargetCreation = 1, FoundationJobResult = true });

        AssertCovered(Build(Failed(result)));
        AssertNotCovered(Build(Failed(result, Input("paid"))));
        AssertNotCovered(Build(FailedAgain(result)));
    }

    [Fact]
    public void A_page_of_a_published_event_is_committed_as_the_command_to_deliver_it_before_the_deadline()
    {
        var ticket = Row("publish");
        var turn = new TurnOutcome(Workflow)
        {
            Status = null, Consumed = [ticket], FoundationPublicationSequence = 7,
            FoundationCatchUpStep = ticket.Message.InboxKey, FoundationCatchUpExpected = 2, FoundationCatchUpBefore = 900
        };

        var command = Assert.IsType<DeliverPublishedEvent>(Build(turn).Command);

        Assert.Equal((new PublicationAttempt(ticket.Message.InboxKey, Sequence: 7, Attempts: 2), 900), (command.Attempt, command.Deadline));
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void A_failed_delivery_of_a_published_event_is_committed_as_the_command_to_count_it(int attempts, bool isLast)
    {
        var key = Row("publish").Message.InboxKey;
        var turn = new TurnOutcome(Workflow) { Status = null, FoundationPublicationSequence = 7, FoundationCatchUpFailed = new(key, attempts, Limit: 3) };

        var command = Assert.IsType<FailPublishedEvent>(Build(turn).Command);

        Assert.Equal((new PublicationAttempt(key, Sequence: 7, attempts), isLast), (command.Attempt, command.IsLast));
    }

    [Fact]
    public void An_actor_that_parks_because_its_event_could_not_be_delivered_names_the_last_attempt()
    {
        var ticket = Input("publish");
        var turn = Failed(ticket);
        (turn.FoundationPublicationSequence, turn.FoundationCatchUpFailed) = (7, new(ticket.Message.InboxKey, Attempts: 3, Limit: 3));

        var command = Assert.IsType<ParkActor>(Build(turn).Command);

        Assert.Equal(new UnpublishedEvent(ticket.Message, new(ticket.Message.InboxKey, Sequence: 7, Attempts: 3)), command.Unpublished);
        Assert.Empty(command.Inputs);
        AssertCovered(Build(turn));
    }

    private TurnCommit Build(TurnOutcome turn, IActorType? type = null, RootCreatorWitness? promotion = null) =>
        Assert.Single(new TurnCommitBuilder(type ?? new PlainType(), Flaw.None).Build([turn], _ => promotion, _held));

    /// <summary>What the command to park carries for an actor that was started in memory, or null.</summary>
    private static InlineParkWitness? InMemoryStart(TurnCommit commit) => (commit.Command as ParkActor)?.InMemoryStart;

    /// <summary>A message to the run that the tests of parks use.</summary>
    private Delivery Input(string id) => Row(id, message => message with { TargetCreation = 1 });

    /// <summary>What the Worker makes of a turn that failed on <paramref name="taken"/>: the run parks.</summary>
    private static TurnOutcome Failed(params Delivery[] taken)
    {
        var turn = FailedAgain(taken);
        turn.OpensPark = true;
        return turn;
    }

    /// <summary>What the Worker makes of a turn that failed on <paramref name="taken"/> when the run is parked already.</summary>
    private static TurnOutcome FailedAgain(params Delivery[] taken) => new(Workflow)
    {
        Row = Parked(RootRun()), Consumed = [.. taken], FoundationKeep = ParkKeepReason.Consumed, Journal = """["parked"]""", Unsubscribe = true
    };

    private static void AssertCovered(TurnCommit commit) => Assert.True(Assert.IsType<ParkActor>(commit.Command).Covers(commit));

    private static void AssertNotCovered(TurnCommit commit) => Assert.False(Assert.IsType<ParkActor>(commit.Command).Covers(commit));

    /// <summary>An operator's command that names the park of the workflow.</summary>
    private Delivery ParkCommand(string kind) => Row("command", message => message.WithInboxScope(InboxKey.OccurrenceScope) with
    {
        Kind = kind, TargetCreation = 1, StorageId = "operator/run-1/command", Operator = new(Selection: null) { RootParkMark = new(Revision: 7, At: 100) }
    });

    private static Message Send(string id) => new(id, new InstanceRef(Workflow), "note");

    private static InstanceRow Stored(long creation = 0) =>
        new(Workflow, "order", "order-v1", InstanceStatus.Running, "{}", Revision: 1, Parent: null, Creation: creation);

    /// <summary>The row a park writes: the workflow as it was, now faulted.</summary>
    private static InstanceRow Parked(InstanceRow before) => before with { Status = InstanceStatus.Faulted };

    /// <summary>The row of a workflow whose start was handed to the worker in memory and that has not been written yet.</summary>
    private static InstanceRow Born(Message start) => Stored() with { FoundationInlineBirth = ("tenant", start.InboxKey) };

    /// <summary>A run that the host started by reference and that carries a dispatch header. Such a run is always the first of its workflow.</summary>
    private static InstanceRow RootRun() =>
        Stored(creation: 1) with { FoundationDispatchHeader = new("tenant", "run-1", new("{}", new Dictionary<string, string>())) };

    /// <summary>A workflow that has had turns and whose last checkpoint is in memory only.</summary>
    private static Slot InMemoryWorkflow(InstanceRow checkpoint) => new() { Row = checkpoint, Unwritten = true };

    /// <summary>What the worker keeps for a start that was handed over in memory until the workflow's first write.</summary>
    private static InlineRootCreatorWitness Witness(Message start) => new(new object(), start, () => TimeSpan.FromSeconds(5));

    /// <summary>A start message as a poll returns it, with the witness the store made for it.</summary>
    private static Delivery PolledStart(out RootCreatorWitness witness)
    {
        var start = Send("start");
        witness = new StoreWitness(start);
        return new Delivery(start, 1) { Durable = true, RootCreator = witness };
    }

    /// <summary>A message that is a row in the inbox table and that the worker holds.</summary>
    private Delivery Row(string id, Func<Message, Message>? change = null, long seq = 1) => Hold(id, durable: true, change, seq);

    /// <summary>A message that the worker holds in memory and has not written.</summary>
    private Delivery InMemory(string id, Func<Message, Message>? change = null, long seq = 1) => Hold(id, durable: false, change, seq);

    /// <summary>A row that waits in the workflow's inbox.</summary>
    private Delivery Waiting(Slot slot, string id, long seq)
    {
        var delivery = Row(id, seq: seq);
        slot.Inbox.Add(delivery);
        return delivery;
    }

    /// <summary>A row that an earlier turn handed back and that waits in the workflow's inbox.</summary>
    private Delivery Held(Slot slot, string id, long seq)
    {
        var delivery = Waiting(slot, id, seq);
        delivery.Held = true;
        return delivery;
    }

    /// <summary>A job that this worker ran to its end: the ticket now carries the result, and the ticket as issued is kept beside it.</summary>
    private Delivery Completed(string id, bool durable)
    {
        var completion = Hold(id, durable, message => message with { Kind = Kinds.JobFinished }, seq: 1);
        (completion.CompletedJob, completion.Original) = (true, new Message(id, new InstanceRef(Workflow), Kinds.Job));
        return completion;
    }

    /// <summary>What the Worker does when a turn hands back the result of a job: a new message replaces the ticket and is written with the turn.</summary>
    private static Message HandBackResult(TurnOutcome turn, Delivery completion)
    {
        var result = completion.Message with { Id = completion.Message.Id + "/result", FoundationJobResult = true, FoundationHeldJobResult = true };
        (turn.HeldJobResults ??= []).Add(completion, result);
        turn.Sent.Add(result);
        turn.Promoted.Add(result.InboxKey);
        return result;
    }

    private Delivery Hold(string id, bool durable, Func<Message, Message>? change, long seq)
    {
        var message = Send(id);
        var delivery = new Delivery(change?.Invoke(message) ?? message, seq) { Durable = durable };
        _held[delivery.Message.InboxKey] = delivery;
        return delivery;
    }

    /// <summary>The witness a store makes for a start message it returns from a poll.</summary>
    private sealed record StoreWitness(Message Start) : RootCreatorWitness(Start);

    private class PlainType : IActorType
    {
        public bool Withholds(InstanceRow row, ITurnServices services) => false;
        public TurnOutcome? Command(TurnInput input) => null;
        public ValueTask<TurnOutcome> TurnAsync(TurnInput input) => throw new NotSupportedException();
        public TurnOutcome Park(InstanceRow? row, string actor, IReadOnlyList<Delivery> taken, StartSpec? spec, string error) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(string model, IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>A type that takes engine commands and whose inputs make the workflow look again at the messages it handed back.</summary>
    private sealed class RevisitingType(bool takesCommands = true, bool revisits = true) : PlainType, IActorType
    {
        public bool SupportsFoundationOperator(InstanceRow? row) => takesCommands;
        public bool RevisitsHeld(string? model, InstanceRow row, Delivery delivery) => revisits;
    }

    /// <summary>A type that can tell the store when a job with a deadline published its result.</summary>
    private sealed class TimedJobType : PlainType, IActorType
    {
        Func<CancellationToken, ValueTask<long>>? IActorType.RootTimedJobPublicationClock => _ => ValueTask.FromResult(0L);
    }
}
