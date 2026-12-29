using Elsa.Actors.Storage;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed class InboxKeyTests
{
    [Fact]
    public void The_scope_distinguishes_legacy_tickets_with_the_same_id()
    {
        Assert.Equal(new InboxKey("a!b!c", 4), InboxKey.Ticket("a!b", "c"));
        Assert.Equal(new InboxKey("a!b!c", 2), InboxKey.Ticket("a", "b!c"));
    }

    [Fact]
    public void A_restarted_job_keeps_the_creation_scope_and_length_prefixed_key()
    {
        Assert.Equal(new InboxKey("c3_a!b_12!5_x!#g3", 10), InboxKey.Ticket("a!b", "x!#g3", 12));
        Assert.Equal(new InboxKey("c3_a!b_12!5_x!#g3#g4", 10), InboxKey.Ticket("a!b", "x!#g3", 12, 4));
        Assert.Equal(new InboxKey("c3_a!b_12!5_x!#g3#g4/result", 10), InboxKey.JobResult("a!b", "x!#g3", 12, 4));
    }

    [Fact]
    public void The_same_wire_id_does_not_merge_different_sources_or_event_matches()
    {
        InboxKey outside = "same";
        Assert.Equal(0L, outside.Scope);
        Assert.Equal(new InboxKey("same", -1), InboxKey.Issued("same"));
        Assert.Equal(new InboxKey("same", (long)int.MaxValue + 5), InboxKey.Custom("abc", "same"));
        Assert.Equal(long.MaxValue, InboxKey.ChildCreatorScope);
        Assert.Equal(-2L, InboxKey.EventDeliveryScope);
        Assert.Equal(-3L, InboxKey.EventCreatorScope);
        Assert.Equal(-4L, InboxKey.FoundationOccurrenceScope);
        var first = new InboxKey("same", InboxKey.EventDeliveryScope, "first");
        Assert.NotEqual(first, first with { Match = "second" });
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, -1)]
    public void A_generation_requires_a_qualified_creation_and_cannot_be_negative(long creation, long generation)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => InboxKey.Ticket("a", "key", creation, generation));
        Assert.Throws<ArgumentOutOfRangeException>(() => InboxKey.JobResult("a", "key", creation, generation));
    }
}
