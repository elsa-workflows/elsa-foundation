using Elsa.Workflows.Design.Core.Models;
using Xunit;

namespace Elsa.Activities.Sequence.Tests;

public sealed class SequenceChildResultFactsTests : IDisposable
{
    private readonly SequenceStructureTestServices _services = new();

    public void Dispose() => _services.Dispose();

    [Theory]
    [InlineData("first", "last", ActivityChildResultAvailability.Definite)]
    [InlineData("last", "first", ActivityChildResultAvailability.Unavailable)]
    [InlineData("first", "first", ActivityChildResultAvailability.Unavailable)]
    public void Result_availability_follows_authored_child_order(string producer, string consumer, ActivityChildResultAvailability expected)
    {
        var facts = _services.Structures.AssessChildResult(SequenceStructureTestServices.Sequence("first", "middle", "last"), producer, consumer);

        Assert.Equal(expected, facts.Availability);
        Assert.False(facts.IsCyclicBackEdge);
        Assert.False(facts.MayRunConcurrently);
        Assert.False(facts.AreMutuallyExclusive);
        // A Sequence runs each child once per run, so a result binding that names only the producer is unambiguous.
        Assert.False(facts.EarlierProducerRunCanReachConsumer);
    }

    [Fact]
    public void Prior_results_are_ranked_nearest_first()
    {
        var sequence = SequenceStructureTestServices.Sequence("first", "middle", "last");

        Assert.Equal(["middle", "first"], _services.Structures.ChildrenCompletedBefore(sequence, "last"));
        Assert.Empty(_services.Structures.ChildrenCompletedBefore(sequence, "first")!);
        Assert.Null(_services.Structures.ChildrenCompletedBefore(sequence, "missing"));
    }

    [Theory]
    [InlineData("missing", "last")]
    [InlineData("first", "missing")]
    [InlineData("FIRST", "last")]
    public void An_unknown_direct_child_cannot_supply_a_result(string producer, string consumer)
    {
        var facts = _services.Structures.AssessChildResult(SequenceStructureTestServices.Sequence("first", "last"), producer, consumer);

        Assert.Equal(ActivityChildResultAvailability.Unavailable, facts.Availability);
        Assert.Null(facts.MayRunConcurrently);
    }
}
