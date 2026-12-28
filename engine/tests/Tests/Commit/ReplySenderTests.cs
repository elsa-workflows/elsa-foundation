using Elsa.Actors.Addressing;
using Elsa.Workflows.Engine.Commit;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Commit;

public sealed class ReplySenderTests
{
    private const string Workflow = "orders/1";
    private readonly Sent _sent = new();
    private long _now = 1_000;

    [Fact]
    public void Once_the_commit_has_landed_the_caller_of_an_input_hears_what_the_turn_produced_and_stays_for_more()
    {
        var caller = Caller("request-1");
        var turn = Turn(consumed: [Input(caller)], emitted: ["first", "second"]);

        Sender().Release(turn, ReplyRelease.AfterCommit);

        Assert.Equal([(Request.Response, "first"), (Request.Response, "second")], _sent.To("request-1").Select(reply => (reply.Channel, reply.Item)));
        Assert.Equal(["node-a", "node-a"], _sent.NodesOf("request-1"));
        Assert.Equal([caller], turn.Slot!.Replies.Select(route => route.Address));
    }

    [Fact]
    public void A_caller_that_waits_for_the_commit_hears_nothing_on_the_early_pass_and_one_that_opted_out_hears_it_then()
    {
        var patient = Caller("patient");
        var early = Caller("early", beforeCommit: true);
        var turn = Turn(consumed: [Input(patient), Input(early)], emitted: ["output"]);

        Sender().Release(turn, ReplyRelease.BeforeCommit, early: true);

        Assert.Empty(_sent.To("patient"));
        Assert.Equal(["output"], _sent.To("early").Select(reply => reply.Item));
    }

    [Fact]
    public void A_caller_that_opted_out_hears_each_output_once_over_the_two_passes()
    {
        var turn = Turn(consumed: [Input(Caller("early", beforeCommit: true)), Input(Caller("patient"))], emitted: ["output"]);
        var sender = Sender();

        sender.Release(turn, ReplyRelease.BeforeCommit, early: true);
        sender.Release(turn, ReplyRelease.AfterCommit);

        Assert.Equal(["output"], _sent.To("early").Select(reply => reply.Item));
        Assert.Equal(["output"], _sent.To("patient").Select(reply => reply.Item));
    }

    [Fact]
    public void A_request_bound_to_a_tenant_takes_the_first_output_as_its_answer_and_waits_no_longer()
    {
        var caller = Caller("request-1");
        var turn = Turn(consumed: [Input(caller, tenant: "acme")], emitted: ["first", "second"]);

        Sender().Release(turn, ReplyRelease.AfterCommit);

        var reply = Assert.Single(_sent.To("request-1"));
        Assert.Equal(("first", "acme"), (reply.Item, reply.Tenant));
        Assert.Empty(turn.Slot!.Replies);
    }

    [Fact]
    public void When_the_workflow_ends_every_caller_is_told_how_and_nobody_waits_any_more()
    {
        var turn = Turn(consumed: [Input(Caller("request-1"))], status: InstanceStatus.Finished);

        Sender().Release(turn, ReplyRelease.AfterCommit);

        var end = Assert.Single(_sent.To("request-1"));
        Assert.Equal((InstanceStatus.Finished, null, null), (end.Status, end.Channel, end.Error));
        Assert.Empty(turn.Slot!.Replies);
    }

    [Fact]
    public void A_request_bound_to_a_tenant_whose_workflow_ends_without_output_is_told_the_end()
    {
        var turn = Turn(consumed: [Input(Caller("request-1"), tenant: "acme")], status: InstanceStatus.Finished);

        Sender().Release(turn, ReplyRelease.AfterCommit);

        var end = Assert.Single(_sent.To("request-1"));
        Assert.Equal((InstanceStatus.Finished, "acme"), (end.Status, end.Tenant));
    }

    [Fact]
    public void A_caller_of_a_workflow_that_does_not_exist_is_told_that_it_is_missing()
    {
        var turn = Turn(consumed: [Input(Caller("request-1"))], status: null);

        Sender().Release(turn, ReplyRelease.AfterCommit);

        Assert.Equal("missing", Assert.Single(_sent.To("request-1")).Error);
    }

    [Fact]
    public void The_early_pass_never_ends_a_wait()
    {
        var turn = Turn(consumed: [Input(Caller("early", beforeCommit: true))], status: InstanceStatus.Finished);

        Sender().Release(turn, ReplyRelease.BeforeCommit, early: true);

        Assert.Empty(_sent.To("early"));
        Assert.Single(turn.Slot!.Replies);
    }

    [Fact]
    public void A_caller_whose_deadline_has_passed_is_not_remembered_and_is_sent_nothing()
    {
        var late = Caller("late", deadline: _now);
        var turn = Turn(consumed: [Input(late)], emitted: ["output"]);

        Sender().Release(turn, ReplyRelease.AfterCommit);

        Assert.Empty(_sent.To("late"));
        Assert.Empty(turn.Slot!.Replies);
    }

    [Fact]
    public void A_caller_that_was_remembered_is_forgotten_at_its_deadline()
    {
        var slot = new Slot();
        slot.Replies.Add(new(Caller("short", deadline: 1_500), null));
        slot.Replies.Add(new(Caller("long", deadline: 9_000), null));
        var another = new Slot();
        another.Replies.Add(new(Caller("other", deadline: 1_200), null));
        var sender = Sender();

        _now = 1_500;
        sender.Unpin([slot, another]);

        Assert.Equal([Caller("long", deadline: 9_000)], slot.Replies.Select(route => route.Address));
        Assert.Empty(another.Replies);
    }

    [Fact]
    public void A_reply_the_turn_addressed_to_one_input_goes_to_that_caller_alone_once_the_commit_has_landed()
    {
        var answered = Input(Caller("answered"));
        var other = Input(Caller("other"));
        var turn = Turn(consumed: [answered, other]);
        turn.ReplyTo(answered, "accepted");
        var sender = Sender();

        sender.Release(turn, ReplyRelease.BeforeCommit, early: true);
        sender.ReleaseExplicit(turn, early: true);
        Assert.Empty(_sent.To("answered"));

        sender.Release(turn, ReplyRelease.AfterCommit);
        sender.ReleaseExplicit(turn, early: false);
        var reply = Assert.Single(_sent.To("answered"));
        Assert.Equal((Request.Response, "accepted", "c8_orders/1_1#0.reply:0"), (reply.Channel, reply.Item, reply.Key));
        Assert.Empty(_sent.To("other"));
        Assert.Equal([Caller("other")], turn.Slot!.Replies.Select(route => route.Address));
    }

    [Fact]
    public void A_reply_to_a_request_bound_to_a_tenant_carries_the_tenant_and_the_revision_of_its_turn()
    {
        var input = Input(Caller("request-1"), tenant: "acme");
        var turn = Turn(consumed: [input]);
        turn.Revision = 7;
        turn.ReplyTo(input, "accepted");

        Sender().ReleaseExplicit(turn, early: false);

        var reply = Assert.Single(_sent.To("request-1"));
        Assert.Equal(("acme", "c8_orders/1_1#7.reply:0"), (reply.Tenant, reply.Key));
    }

    [Fact]
    public void Every_reply_of_a_turn_has_its_own_key_so_that_a_caller_can_tell_a_repeat_from_a_new_one()
    {
        var turn = Turn(consumed: [Input(Caller("request-1"))], emitted: ["first", "second"], status: InstanceStatus.Finished);
        turn.Revision = 7;

        Sender().Release(turn, ReplyRelease.AfterCommit);

        Assert.Equal(["c8_orders/1_1#7.0", "c8_orders/1_1#7.1", "c8_orders/1_1#end"], _sent.To("request-1").Select(reply => reply.Key));
    }

    [Fact]
    public void Before_the_commit_a_reply_names_the_run_that_the_turn_is_about_to_write()
    {
        var turn = Turn(consumed: [Input(Caller("early", beforeCommit: true))], emitted: ["output"]);
        turn.Slot!.Row = Stored(creation: 2) with { Retired = true };
        (turn.Row, turn.Revision) = (Stored(creation: 3), 1);

        Sender().Release(turn, ReplyRelease.BeforeCommit, early: true);

        Assert.Equal("c8_orders/1_3#1.0", Assert.Single(_sent.To("early")).Key);
    }

    [Fact]
    public void A_reply_of_a_turn_that_wrote_no_row_names_the_run_in_memory()
    {
        var turn = Turn(consumed: [Input(Caller("request-1"))], emitted: ["output"]);
        turn.Slot!.Row = Stored(creation: 2);

        Sender().Release(turn, ReplyRelease.WriteFree);

        Assert.Equal("c8_orders/1_2#0.0", Assert.Single(_sent.To("request-1")).Key);
    }

    [Fact]
    public void A_bound_request_that_was_answered_before_the_commit_is_not_answered_again_after_it()
    {
        var turn = Turn(consumed: [Input(Caller("early", beforeCommit: true), tenant: "acme")], emitted: ["output"], status: InstanceStatus.Finished);
        var sender = Sender();

        sender.Release(turn, ReplyRelease.BeforeCommit, early: true);
        sender.Release(turn, ReplyRelease.AfterCommit);

        Assert.Equal(["output"], _sent.To("early").Select(reply => reply.Item));
    }

    [Fact]
    public void A_caller_that_was_remembered_gets_nothing_once_its_deadline_has_passed()
    {
        var slot = new Slot();
        slot.Replies.Add(new(Caller("short", deadline: 1_500), null));
        var turn = Turn(consumed: [Note()], emitted: ["output"], status: InstanceStatus.Finished);
        turn.Slot = slot;

        _now = 1_500;
        Sender().Release(turn, ReplyRelease.AfterCommit);

        Assert.Empty(_sent.To("short"));
    }

    [Fact]
    public void A_reply_of_an_actors_turn_to_a_caller_that_opted_out_goes_before_the_commit()
    {
        var input = Input(Caller("early", beforeCommit: true));
        var turn = Turn(consumed: [input]);
        turn.Replied.Add(new(input.Message.InboxKey, input.Message.ReplyTo!, Request.Response, "refused") { FromFoundation = true });

        Sender().ReleaseExplicit(turn, early: true);

        Assert.Equal(["refused"], _sent.To("early").Select(reply => reply.Item));
    }

    [Fact]
    public void A_reply_of_any_other_turn_waits_for_the_commit_even_if_its_caller_opted_out()
    {
        var input = Input(Caller("early", beforeCommit: true));
        var turn = Turn(consumed: [input]);
        turn.ReplyTo(input, "accepted");
        var sender = Sender();

        sender.ReleaseExplicit(turn, early: true);
        Assert.Empty(_sent.To("early"));

        sender.ReleaseExplicit(turn, early: false);
        Assert.Equal(["accepted"], _sent.To("early").Select(reply => reply.Item));
    }

    [Fact]
    public void A_caller_that_an_actors_turn_answered_itself_no_longer_waits_for_output()
    {
        var caller = Caller("request-1");
        var again = Input(caller);
        var turn = Turn(consumed: [again], emitted: ["output"]);
        turn.Slot!.Replies.Add(new(caller, null));        // remembered by an earlier turn
        turn.Replied.Add(new(again.Message.InboxKey, caller, Request.Response, "answer") { FromFoundation = true });

        Sender().Release(turn, ReplyRelease.AfterCommit);

        Assert.Empty(turn.Slot.Replies);
        Assert.Empty(_sent.To("request-1"));
    }

    [Fact]
    public void A_caller_that_any_other_turn_answered_keeps_waiting_for_output()
    {
        var caller = Caller("request-1");
        var again = Input(caller);
        var turn = Turn(consumed: [again], emitted: ["output"]);
        turn.Slot!.Replies.Add(new(caller, null));        // remembered by an earlier turn
        turn.ReplyTo(again, "answer");

        Sender().Release(turn, ReplyRelease.AfterCommit);

        Assert.Equal(["output"], _sent.To("request-1").Select(reply => reply.Item));
        Assert.Single(turn.Slot.Replies);
    }

    [Fact]
    public void A_command_that_a_parking_run_gives_back_does_not_leave_its_caller_waiting_on_the_park()
    {
        var command = new Delivery(new Message("terminate", new InstanceRef(Workflow), Kinds.Terminate, ReplyTo: Caller("operator"))
            { Operator = new(Selection: null) { RootHeldReply = true } }.WithInboxScope(InboxKey.FoundationOccurrenceScope), 1);
        var fault = Input(Caller("request-1"));
        var turn = Turn(consumed: [command, fault], status: InstanceStatus.Faulted);
        (turn.Row, turn.OpensPark) = (RootRun() with { Status = InstanceStatus.Faulted }, true);

        Sender().Release(turn, ReplyRelease.AfterCommit);

        Assert.Empty(_sent.To("operator"));
        Assert.Equal(InstanceStatus.Faulted, Assert.Single(_sent.To("request-1")).Status);
    }

    [Fact]
    public void A_wait_can_be_ended_without_a_result()
    {
        Sender().End(new(Caller("request-1"), "acme"), "c8_orders/1_1#retired", "missing");

        var end = Assert.Single(_sent.To("request-1"));
        Assert.Equal(("c8_orders/1_1#retired", "missing", "acme", null), (end.Key, end.Error, end.Tenant, end.Status));
    }

    [Fact]
    public void A_reply_that_cannot_be_sent_is_dropped_and_the_caller_is_treated_as_usual()
    {
        _sent.Fails = true;
        var turn = Turn(consumed: [Input(Caller("request-1"))], emitted: ["output"], status: InstanceStatus.Finished);

        Sender().Release(turn, ReplyRelease.AfterCommit);

        Assert.Empty(turn.Slot!.Replies);
    }

    [Fact]
    public void A_reply_that_cannot_be_sent_is_not_reported_as_sent()
    {
        _sent.Fails = true;
        var reported = 0;
        var sender = new ReplySender(new() { Transport = _sent, OnEmittedReply = (_, _, _, _) => reported++ }, () => _now);

        sender.Release(Turn(consumed: [Input(Caller("request-1"))], emitted: ["output"]), ReplyRelease.AfterCommit);

        Assert.Equal(0, reported);
    }

    [Fact]
    public void The_test_hook_for_outputs_is_not_told_about_the_end_of_a_wait()
    {
        var reported = 0;
        var sender = new ReplySender(new() { Transport = _sent, OnEmittedReply = (_, _, _, _) => reported++ }, () => _now);

        sender.Release(Turn(consumed: [Input(Caller("request-1"))], status: InstanceStatus.Finished), ReplyRelease.AfterCommit);

        Assert.Single(_sent.To("request-1"));
        Assert.Equal(0, reported);
    }

    [Fact]
    public void The_test_hook_for_refusals_is_told_which_start_message_was_refused()
    {
        List<(string Node, object? Item, Message Refused)> seen = [];
        var sender = new ReplySender(new() { Transport = _sent, OnCreationRefused = (node, reply, refused) => seen.Add((node, reply.Item, refused)) }, () => _now);
        var input = Input(Caller("request-1"));
        var refusal = Turn(consumed: [input]);
        refusal.ReplyTo(input, "refused", creationRefusal: true);
        var answered = Input(Caller("request-2"));
        var ordinary = Turn(consumed: [answered]);
        ordinary.ReplyTo(answered, "accepted");

        sender.ReleaseExplicit(refusal, early: false);
        sender.ReleaseExplicit(ordinary, early: false);

        Assert.Equal([("node-a", (object?)"refused", input.Message)], seen);
    }

    [Fact]
    public void The_test_hook_is_told_the_phase_of_each_output_it_sent()
    {
        List<(string Node, object? Item, long Revision, ReplyRelease Phase)> seen = [];
        var sender = new ReplySender(new() { Transport = _sent, OnEmittedReply = (node, reply, revision, phase) => seen.Add((node, reply.Item, revision, phase)) }, () => _now);
        var turn = Turn(consumed: [Input(Caller("request-1"))], emitted: ["output"]);
        turn.Revision = 7;

        sender.Release(turn, ReplyRelease.WriteFree);

        Assert.Equal([("node-a", (object?)"output", 7L, ReplyRelease.WriteFree)], seen);
    }

    private ReplySender Sender() => new(new() { Transport = _sent }, () => _now);

    private string Caller(string request, long deadline = 60_000, bool beforeCommit = false) => ReplyTo.Of("node-a", request, deadline, beforeCommit);

    private static Delivery Input(string caller, string? tenant = null) =>
        new(new Message($"input-for-{caller}", new InstanceRef(Workflow), "note", ReplyTo: caller), 1) { ReplyTenant = tenant };

    /// <summary>A message without a caller that waits for an answer.</summary>
    private static Delivery Note() => new(new Message("note", new InstanceRef(Workflow), "note"), 1);

    /// <summary>A turn of a workflow in its first run. A turn without a status found no workflow, so there is no row either.</summary>
    private static TurnOutcome Turn(List<Delivery> consumed, object?[]? emitted = null, InstanceStatus? status = InstanceStatus.Running) => new(Workflow)
    {
        Slot = new Slot { Row = status is { } stored ? Stored(creation: 1) with { Status = stored } : null }, Consumed = consumed, Status = status,
        Emitted = [.. (emitted ?? []).Select(item => (Request.Response, item))]
    };

    private static InstanceRow Stored(long creation) =>
        new(Workflow, "order", "order-v1", InstanceStatus.Running, "{}", Revision: 1, Parent: null, Creation: creation);

    /// <summary>A run that the host started by reference and that carries a dispatch header. Such a run is always the first of its workflow.</summary>
    private static InstanceRow RootRun() =>
        Stored(creation: 1) with { FoundationDispatchHeader = new("tenant", "run-1", new("{}", new Dictionary<string, string>())) };

    /// <summary>The transport between nodes, as a list of what was sent.</summary>
    private sealed class Sent : IReplyTransport
    {
        private readonly List<(string Node, Reply Reply)> _replies = [];
        public bool Fails { get; set; }

        public void Send(string node, Reply reply)
        {
            if (Fails) throw new InvalidOperationException("The other node is gone.");
            _replies.Add((node, reply));
        }

        public IEnumerable<Reply> To(string request) => _replies.Where(sent => sent.Reply.Request == request).Select(sent => sent.Reply);

        public IEnumerable<string> NodesOf(string request) => _replies.Where(sent => sent.Reply.Request == request).Select(sent => sent.Node);
    }
}
