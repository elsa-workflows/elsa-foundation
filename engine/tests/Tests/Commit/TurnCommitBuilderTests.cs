using Elsa.Workflows.Engine.Commit;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Commit;

public sealed class TurnCommitBuilderTests
{
    private const string Workflow = "orders/1";
    private readonly Dictionary<InboxKey, Delivery> _held = [];

    [Fact]
    public void A_consumed_row_is_deleted_and_a_consumed_message_that_was_never_written_is_not_named()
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
    public void A_cancelled_message_is_deleted_only_if_it_is_a_row()
    {
        var written = Row("timer-1");
        var inMemory = InMemory("timer-2");
        var unknown = new InboxKey("timer-3");     // not held here: it may be a row that a poll has not read yet
        var turn = new TurnOutcome(Workflow) { Cancelled = [written.Message.InboxKey, inMemory.Message.InboxKey, unknown] };

        var commit = Build(turn);

        Assert.Equal([written.Message.InboxKey, unknown], commit.Consumed);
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
    public void A_turn_that_parks_its_workflow_keeps_the_rows_it_consumed_for_that_workflow_and_says_why()
    {
        var parked = Stored(creation: 3);
        var input = Row("paid", message => message with { TargetCreation = 3 });
        var forAnEarlierRun = Row("late", message => message with { TargetCreation = 2 });
        var forAnotherWorkflow = Row("stray", message => message with { Target = new InstanceRef("orders/2"), TargetCreation = 3 });
        var ticketNobodyIssued = Row("forged", message => message with { Kind = Kinds.Job, TargetCreation = 3 });
        var turn = new TurnOutcome(Workflow)
        {
            Row = parked, Consumed = [input, forAnEarlierRun, forAnotherWorkflow, ticketNobodyIssued], FoundationKeep = ParkKeepReason.Consumed
        };

        var commit = Build(turn);

        Assert.Equal([input.Message.InboxKey], commit.Done);
        Assert.Equal([forAnEarlierRun.Message.InboxKey, forAnotherWorkflow.Message.InboxKey, ticketNobodyIssued.Message.InboxKey], commit.Consumed);
        Assert.Equal(ParkKeepReason.Consumed, Assert.Single(commit.FoundationKept!).Value);
        Assert.Null(commit.FoundationRootParkInputs);
    }

    [Fact]
    public void A_single_input_that_revisits_held_messages_releases_the_held_rows_that_came_before_it()
    {
        var slot = new Slot();
        var before = Held(slot, "question-1", seq: 1);
        Held(slot, "in-a-turn", seq: 2).Taken = true;
        Held(slot, "in-memory", seq: 3).Durable = false;
        var stimulus = Row("answer", seq: 4);
        Held(slot, "question-2", seq: 5);
        var turn = new TurnOutcome(Workflow) { Row = Stored(), Slot = slot, Consumed = [stimulus] };

        Assert.Equal([before.Message.InboxKey], Build(turn, new RevisitingType()).FoundationReleasedHolds);
        Assert.Null(Build(turn).FoundationReleasedHolds);
    }

    [Fact]
    public void A_held_row_that_the_batch_deletes_is_not_released_as_well()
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
    public void There_is_one_commit_per_turn_in_the_order_given()
    {
        var commits = new TurnCommitBuilder(new PlainType(), Flaw.None)
            .Build([new TurnOutcome("orders/2"), new TurnOutcome("orders/1")], _ => null, _held);

        Assert.Equal(["orders/2", "orders/1"], commits.Select(commit => commit.Instance));
    }

    [Fact]
    public void A_start_handed_over_in_memory_whose_first_turn_parks_writes_its_start_message_as_a_failed_input()
    {
        var start = Send("start");
        var witness = Witness(start);
        var turn = new TurnOutcome(Workflow) { Row = Born(start), Slot = new Slot(), Consumed = [new Delivery(start, 1)], OpensPark = true };

        var commit = Build(turn, promotion: witness);

        Assert.Same(witness, commit.RootCreator);
        Assert.Null(commit.FoundationInlinePark!.Checkpoint);
        Assert.Equal([new InlineParkInput(start, Failed: true)], commit.FoundationInlinePark.Inputs);
    }

    [Fact]
    public void A_workflow_kept_in_memory_that_parks_writes_its_checkpoint_and_its_messages_in_inbox_order_instead_of_sending()
    {
        var start = Send("start");
        var checkpoint = Born(start);
        var waiting = InMemory("timer", seq: 1);
        var failed = InMemory("reply", seq: 2);
        var turn = new TurnOutcome(Workflow)
        {
            Row = checkpoint, Slot = new Slot { Row = checkpoint, Unwritten = true }, Consumed = [failed], Sent = [waiting.Message], OpensPark = true
        };

        var commit = Build(turn, promotion: Witness(start));

        Assert.Same(checkpoint, commit.FoundationInlinePark!.Checkpoint);
        Assert.Equal([new InlineParkInput(waiting.Message, Failed: false), new InlineParkInput(failed.Message, Failed: true)], commit.FoundationInlinePark.Inputs);
        Assert.Empty(commit.Sent);
    }

    [Fact]
    public void A_park_is_written_the_ordinary_way_when_anything_it_touches_is_already_a_row_or_is_new()
    {
        var start = Send("start");
        var checkpoint = Born(start);
        var sent = Send("invoice");
        var withRow = new TurnOutcome(Workflow)
        {
            Row = checkpoint, Slot = new Slot { Row = checkpoint, Unwritten = true }, Consumed = [Row("paid")], OpensPark = true
        };
        var withNewSend = new TurnOutcome(Workflow)
        {
            Row = checkpoint, Slot = new Slot { Row = checkpoint, Unwritten = true }, Consumed = [InMemory("reply")], Sent = [sent], OpensPark = true
        };

        var alreadyWritten = new TurnOutcome(Workflow)
        {
            Row = checkpoint, Slot = new Slot { Row = checkpoint }, Consumed = [InMemory("reply")], OpensPark = true
        };

        var replaced = InMemory("timer");
        var withReplacedSend = new TurnOutcome(Workflow)
        {
            Row = checkpoint, Slot = new Slot { Row = checkpoint, Unwritten = true }, Consumed = [InMemory("reply")],
            Sent = [replaced.Message with { Due = 5 }], OpensPark = true
        };

        Assert.Null(Build(withRow, promotion: Witness(start)).FoundationInlinePark);
        Assert.Null(Build(alreadyWritten, promotion: Witness(start)).FoundationInlinePark);
        Assert.Null(Build(withReplacedSend, promotion: Witness(start)).FoundationInlinePark);
        var commit = Build(withNewSend, promotion: Witness(start));
        Assert.Null(commit.FoundationInlinePark);
        Assert.Equal([sent], commit.Sent);
    }

    [Fact]
    public void A_start_read_from_the_inbox_carries_its_witness_only_when_it_creates_the_workflow()
    {
        var start = Send("start");
        var witness = Witness(start);
        var polled = new Delivery(start, 1) { Durable = true, RootCreator = witness };

        Assert.Same(witness, Build(new TurnOutcome(Workflow) { Row = Stored(), Consumed = [polled] }).RootCreator);
        Assert.Null(Build(new TurnOutcome(Workflow) { Row = Stored(), Expected = 1, Consumed = [polled] }).RootCreator);
    }

    [Fact]
    public void A_job_result_the_turn_handed_back_replaces_its_ticket_row_with_a_result_row()
    {
        var ticket = Row("job-1");
        var result = Send("job-1/result");
        var turn = new TurnOutcome(Workflow) { Held = [ticket], HeldJobResults = new() { [ticket] = result } };

        var commit = Build(turn);

        Assert.Equal([ticket.Message.InboxKey], commit.Consumed);
        Assert.Empty(commit.Held!);
        Assert.Equal([result.InboxKey], commit.FoundationHeldPromotions);
    }

    [Fact]
    public void A_message_the_turn_recalled_from_itself_is_not_deleted_as_a_cancelled_row()
    {
        var recalled = new InboxKey("timer-1");
        var turn = new TurnOutcome(Workflow) { Cancelled = [recalled], FoundationSelfRecalls = new HashSet<InboxKey> { recalled } };

        Assert.Empty(Build(turn).Consumed);
    }

    [Fact]
    public void An_event_whose_delivery_failed_for_the_last_time_is_kept_and_marked_done()
    {
        var input = Row("event");
        TurnOutcome Turn(int attempts) => new(Workflow)
        {
            Consumed = [input], FoundationPublicationSequence = 7, FoundationCatchUpFailed = new(input.Message.InboxKey, attempts, Limit: 3)
        };

        Assert.Equal([input.Message.InboxKey], Build(Turn(attempts: 3)).Done);
        Assert.Equal([input.Message.InboxKey], Build(Turn(attempts: 2)).Consumed);
    }

    [Fact]
    public void Messages_that_a_workflow_started_in_memory_handed_back_become_rows_with_its_first_write()
    {
        var start = Send("start");
        var handedBack = InMemory("reminder");
        var alreadyARow = Row("approval");

        Assert.Equal([handedBack.Message.InboxKey],
            Build(new TurnOutcome(Workflow) { Row = Born(start), Held = [handedBack, alreadyARow] }).FoundationHeldPromotions);
        Assert.Null(Build(new TurnOutcome(Workflow) { Row = Stored(), Held = [handedBack] }).FoundationHeldPromotions);
    }

    [Fact]
    public void A_run_that_carries_a_dispatch_header_also_passes_on_the_messages_it_keeps_and_the_job_it_completed()
    {
        var run = Stored(creation: 3) with { FoundationDispatchHeader = new("tenant", "run-1", new("{}", new Dictionary<string, string>())) };
        var input = Row("paid", message => message with { TargetCreation = 3 });
        var parks = new TurnOutcome(Workflow) { Row = run, Consumed = [input], FoundationKeep = ParkKeepReason.Consumed };
        var ticket = new Message("job-1", new InstanceRef(Workflow), Kinds.Job);
        var completion = Row("job-1", message => message with { Kind = Kinds.JobFinished });
        (completion.CompletedJob, completion.Original) = (true, ticket);
        var completes = new TurnOutcome(Workflow) { Row = run, Consumed = [completion] };

        Assert.Equal([input.Message], Build(parks).FoundationRootParkInputs);
        var passedOn = Build(completes).FoundationRootJobCompletion!;
        Assert.Equal((ticket.Id, Kinds.Job, Kinds.JobFinished), (passedOn.Original.Id, passedOn.Original.Kind, passedOn.Result.Kind));
        Assert.Null(Build(new TurnOutcome(Workflow) { Row = Stored(), Consumed = [completion] }).FoundationRootJobCompletion);
    }

    private TurnCommit Build(TurnOutcome turn, IActorType? type = null, RootCreatorWitness? promotion = null) =>
        Assert.Single(new TurnCommitBuilder(type ?? new PlainType(), Flaw.None).Build([turn], _ => promotion, _held));

    private static Message Send(string id) => new(id, new InstanceRef(Workflow), "note");

    private static InstanceRow Stored(long creation = 0) =>
        new(Workflow, "order", "order-v1", InstanceStatus.Running, "{}", Revision: 1, Parent: null, Creation: creation);

    /// <summary>The row of a workflow whose start was handed to the worker in memory and that has not been written yet.</summary>
    private static InstanceRow Born(Message start) => Stored() with { FoundationInlineBirth = ("tenant", start.InboxKey) };

    private static InlineRootCreatorWitness Witness(Message start) => new(new object(), start, () => TimeSpan.FromSeconds(5));

    /// <summary>A message that is a row in the inbox table and that the worker holds.</summary>
    private Delivery Row(string id, Func<Message, Message>? change = null, long seq = 1) => Hold(id, durable: true, change, seq);

    /// <summary>A message that the worker holds in memory and has not written.</summary>
    private Delivery InMemory(string id, long seq = 1) => Hold(id, durable: false, null, seq);

    /// <summary>A row that an earlier turn handed back and that waits in the workflow's inbox.</summary>
    private Delivery Held(Slot slot, string id, long seq)
    {
        var delivery = Row(id, seq: seq);
        delivery.Held = true;
        slot.Inbox.Add(delivery);
        return delivery;
    }

    private Delivery Hold(string id, bool durable, Func<Message, Message>? change, long seq)
    {
        var message = Send(id);
        var delivery = new Delivery(change?.Invoke(message) ?? message, seq) { Durable = durable };
        _held[delivery.Message.InboxKey] = delivery;
        return delivery;
    }

    private class PlainType : IActorType
    {
        public bool Withholds(InstanceRow row, ITurnServices services) => false;
        public TurnOutcome? Command(TurnInput input) => null;
        public ValueTask<TurnOutcome> TurnAsync(TurnInput input) => throw new NotSupportedException();
        public TurnOutcome Park(InstanceRow? row, string actor, IReadOnlyList<Delivery> taken, StartSpec? spec, string error) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(string model, IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>A type whose every input makes the workflow look again at the messages it handed back.</summary>
    private sealed class RevisitingType : PlainType, IActorType
    {
        public bool SupportsFoundationOperator(InstanceRow? row) => true;
        public bool RevisitsHeld(string? model, InstanceRow row, Delivery delivery) => true;
    }
}
