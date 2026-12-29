using Elsa.Actors.Addressing;
using Elsa.Workflows.Engine.Durable;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed class TurnOutcomeTests
{
    [Fact]
    public void Refusal_consumes_the_whole_batch_and_answers_each_request_on_its_own_route()
    {
        var target = InstanceRef.In(1, "order");
        var row = new InstanceRow(target.Id, "model", "definition", InstanceStatus.Finished, "{}", 7, null, Creation: 3);
        var first = new Delivery(new Message("a", target, "update", ReplyTo: ReplyTo.Of("node-a", "one", 100), TargetCreation: 2), 1)
            { ReplyTenant = "red" };
        var silent = new Delivery(new Message("b", target, "update"), 2);
        var last = new Delivery(new Message("c", target, Kinds.Start, Start: new("model", "definition", Creation: new(4, 3, "new")),
            ReplyTo: ReplyTo.Of("node-b", "two", 200)), 3) { ReplyTenant = "blue" };

        var outcome = TurnOutcome.Refuse(target.Id, row, [first, silent, last], "WrongCreation", "operation");

        Assert.True(outcome.CreationRefused);
        Assert.Equal(row.Status, outcome.Status);
        Assert.Equal([first, silent, last], outcome.Consumed);
        Assert.Collection(outcome.Replied, reply => Check(reply, first, 2), reply => Check(reply, last, 4));

        void Check(RequestReply reply, Delivery delivery, long requested)
        {
            Assert.Equal(delivery.Message.InboxKey, reply.Message);
            Assert.Equal(delivery.Message.ReplyTo, reply.To);
            Assert.Equal(delivery.ReplyTenant, reply.Tenant);
            Assert.Equal(Request.Response, reply.Channel);
            Assert.Same(delivery.Message, reply.RefusedInput);
            Assert.Equal(new CreationResult(target.Id, "WrongCreation", requested, 3) { OwningOperation = "operation" },
                Assert.IsType<CreationResult>(reply.Item));
        }
    }

    [Fact]
    public void Refusal_without_a_row_or_creation_leaves_both_creations_and_the_status_unknown()
    {
        var target = InstanceRef.In(1, "missing");
        var input = new Delivery(new Message("request", target, "update", ReplyTo: ReplyTo.Of("node", "id", 100)), 1);

        var outcome = TurnOutcome.Refuse(target.Id, null, [input], "Missing");

        Assert.Null(outcome.Status);
        var reply = Assert.Single(outcome.Replied);
        Assert.Equal(new CreationResult(target.Id, "Missing", null, null), Assert.IsType<CreationResult>(reply.Item));
    }
}
