using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;
using Elsa.Actors.Turns;
using Xunit;

namespace Elsa.Actors.Tests.Turns;

public sealed class TurnDispatchTests
{
    private const string Workflow = "orders/1";
    private const string Parent = "orders";

    [Fact]
    public void An_ordinary_message_goes_to_the_actor_type()
    {
        Assert.Null(TurnDispatch.WithoutActor(Workflow, Live(), [Taken(Signal())], creationError: null));
        Assert.Null(TurnDispatch.WithoutActor(Workflow, row: null, [Taken(Unqualified("signal"))], creationError: null));
    }

    [Fact]
    public void Messages_that_may_not_reach_this_creation_are_all_consumed_and_their_callers_told_why()
    {
        var asked = Taken(Signal(replyTo: "caller"));
        var silent = Taken(Signal());

        var outcome = TurnDispatch.WithoutActor(Workflow, Live() with { Status = InstanceStatus.Faulted }, [asked, silent], "WrongCreation")!;

        Assert.True(outcome.CreationRefused);
        Assert.Equal([asked, silent], outcome.Consumed);
        Assert.Equal(["WrongCreation"], Reasons(outcome));
        Assert.Equal(Workflow, outcome.Instance);
        Assert.Equal(InstanceStatus.Faulted, outcome.Status);
        Assert.Null(outcome.Row);
    }

    [Fact]
    public void A_message_is_refused_the_same_way_when_no_row_exists()
    {
        var outcome = TurnDispatch.WithoutActor(Workflow, row: null, [Taken(Signal(replyTo: "caller"))], "WrongCreation")!;

        Assert.True(outcome.CreationRefused);
        Assert.Equal(["WrongCreation"], Reasons(outcome));
        Assert.Null(outcome.Status);
    }

    [Fact]
    public void The_control_message_of_the_rows_own_cascade_sends_the_next_page()
    {
        var (row, control) = Cascading(pages: 2);
        var taken = Taken(control);

        var outcome = TurnDispatch.WithoutActor(Workflow, row, [taken], creationError: null)!;

        Assert.False(outcome.CreationRefused);
        Assert.Equal([taken], outcome.Consumed);
        Assert.Equal(row.Revision + 1, outcome.Row!.Revision);
        Assert.Equal(row.Revision, outcome.Expected);
        Assert.Single(outcome.Sent);
        Assert.Null(outcome.Row.Cascade);
    }

    [Fact]
    public void A_retired_row_still_continues_its_own_cascade()
    {
        var (row, control) = Cascading(pages: 2);

        var outcome = TurnDispatch.WithoutActor(Workflow, row with { Retired = true }, [Taken(control)], "RetiredCreation")!;

        Assert.False(outcome.CreationRefused);
        Assert.NotNull(outcome.FoundationCascade);
    }

    [Fact]
    public void Its_own_control_message_does_not_continue_a_cascade_when_it_may_not_reach_this_creation()
    {
        var (row, control) = Cascading(pages: 2);

        var outcome = TurnDispatch.WithoutActor(Workflow, row, [Taken(control)], "WrongCreation")!;

        AssertPlainRefusal(outcome);
    }

    [Fact]
    public void A_control_message_does_not_continue_a_cascade_together_with_another_message()
    {
        var (row, control) = Cascading(pages: 2);
        var taken = new[] { Taken(control), Taken(Signal()) };

        var outcome = TurnDispatch.WithoutActor(Workflow, row, taken, creationError: null)!;

        AssertPlainRefusal(outcome);
        Assert.Equal(taken, outcome.Consumed);
    }

    [Fact]
    public void A_control_message_the_row_does_not_expect_is_refused_and_never_reaches_the_actor_type()
    {
        var (row, first) = Cascading(pages: 3);
        var afterFirst = CascadeProtocol.Continue(row, Taken(first)).Row!;

        Assert.True(TurnDispatch.WithoutActor(Workflow, afterFirst, [Taken(first)], creationError: null)!.CreationRefused);
        Assert.True(TurnDispatch.WithoutActor(Workflow, Live(), [Taken(first)], creationError: null)!.CreationRefused);
        Assert.True(TurnDispatch.WithoutActor(Workflow, row: null, [Taken(Unqualified(Kinds.Cascade))], creationError: null)!.CreationRefused);
    }

    [Fact]
    public void An_unexpected_control_message_is_answered_as_an_invalid_control()
    {
        var control = new Message("control", new InstanceRef(Workflow), Kinds.Cascade, ReplyTo: "caller");

        var outcome = TurnDispatch.WithoutActor(Workflow, Live(), [Taken(control)], creationError: null)!;

        Assert.Equal(["InvalidControl"], Reasons(outcome));
    }

    [Fact]
    public void Only_the_first_message_decides()
    {
        var (row, control) = Cascading(pages: 2);

        Assert.Null(TurnDispatch.WithoutActor(Workflow, row, [Taken(Signal()), Taken(control)], creationError: null));
    }

    [Fact]
    public void The_terminate_of_the_parents_cascade_is_refused_and_opens_the_cascade_the_retired_row_holds()
    {
        var row = RetiredHoldingCascade();
        var terminate = Taken(CascadeTerminate(row));

        var outcome = TurnDispatch.WithoutActor(Workflow, row, [terminate], "RetiredCreation")!;

        Assert.True(outcome.CreationRefused);
        Assert.Equal([terminate], outcome.Consumed);
        Assert.NotNull(outcome.FoundationCascade);
        Assert.Null(outcome.Row!.HeldCascade);
        Assert.Equal(row.Revision + 1, outcome.Row.Revision);
    }

    [Fact]
    public void The_held_cascade_stays_closed_when_the_terminate_comes_with_another_message()
    {
        var row = RetiredHoldingCascade();
        var taken = new[] { Taken(CascadeTerminate(row)), Taken(Signal()) };

        var outcome = TurnDispatch.WithoutActor(Workflow, row, taken, "RetiredCreation")!;

        AssertPlainRefusal(outcome);
        Assert.Equal(taken, outcome.Consumed);
    }

    [Fact]
    public void The_held_cascade_stays_closed_for_any_message_but_the_terminate_of_the_parents_cascade()
    {
        var row = RetiredHoldingCascade();
        var fromAStranger = CascadeTerminate(row with { Parent = "someone-else" });

        AssertPlainRefusal(TurnDispatch.WithoutActor(Workflow, row, [Taken(Signal())], "RetiredCreation")!);
        AssertPlainRefusal(TurnDispatch.WithoutActor(Workflow, row, [Taken(fromAStranger)], "RetiredCreation")!);
    }

    [Fact]
    public void The_held_cascade_stays_closed_when_the_terminate_is_refused_for_another_reason()
    {
        var row = RetiredHoldingCascade();

        AssertPlainRefusal(TurnDispatch.WithoutActor(Workflow, row, [Taken(CascadeTerminate(row))], "WrongCreation")!);
    }

    /// <summary>A refusal that answers and consumes, and neither writes the row nor touches a cascade.</summary>
    private static void AssertPlainRefusal(TurnOutcome outcome)
    {
        Assert.True(outcome.CreationRefused);
        Assert.Null(outcome.Row);
        Assert.Null(outcome.FoundationCascade);
        Assert.Empty(outcome.Sent);
    }

    private static IEnumerable<string> Reasons(TurnOutcome outcome) =>
        outcome.Replied.Select(reply => Assert.IsType<CreationResult>(reply.Item).Result);

    private static InstanceRow Live() =>
        new(Workflow, "model", "definition", InstanceStatus.Running, "{}", Revision: 3, Parent: Parent, Creation: 2, ParentCreation: 1);

    private static Message Signal(string? replyTo = null) =>
        new(Guid.NewGuid().ToString("N"), new InstanceRef(Workflow), "signal", ReplyTo: replyTo, TargetCreation: 2);

    /// <summary>A message that names no creation, as one to a workflow that has no row may be.</summary>
    private static Message Unqualified(string kind) => new(Guid.NewGuid().ToString("N"), new InstanceRef(Workflow), kind);

    private static Delivery Taken(Message message) => new(message, seq: 1);

    /// <summary>A row whose cascade needs this many pages, after its first page, with the control message that asks for the second.</summary>
    private static (InstanceRow Row, Message Control) Cascading(int pages)
    {
        var children = Children((pages - 1) * CascadeProtocol.PageLimit + 1);
        var opened = CascadeProtocol.Open(new TurnOutcome(Workflow) { Row = Live() }, children);
        return (opened.Row!, opened.Sent.Single(message => message.Kind == Kinds.Cascade));
    }

    private static InstanceRow RetiredHoldingCascade() => Live() with { Retired = true, HeldCascade = Children(1) };

    private static Message CascadeTerminate(InstanceRow child) =>
        new Message("terminate", new InstanceRef(child.Id), Kinds.Terminate, Sender: child.Parent, TargetCreation: child.Creation,
            SenderCreation: child.ParentCreation).AsIssued().AsCascadeTerminate();

    private static CascadeRegistry Children(int count) =>
        new([], [.. Enumerable.Range(0, count).Select(index => new CreationAddress($"{Workflow}/child-{index}", 1))]);
}
