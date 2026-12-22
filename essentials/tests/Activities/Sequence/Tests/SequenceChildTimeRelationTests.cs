using Elsa.Workflows.Design.Core.Models;
using Xunit;

namespace Elsa.Activities.Sequence.Tests;

/// <summary>Spec 266 (FR-008): a Sequence runs its children in authored order, one at a time.</summary>
public sealed class SequenceChildTimeRelationTests : IDisposable
{
    private readonly SequenceStructureTestServices _services = new();

    public void Dispose() => _services.Dispose();

    [Theory]
    [InlineData("first", "last", ActivityChildTimeRelation.FirstBeforeSecond)]
    [InlineData("last", "first", ActivityChildTimeRelation.SecondBeforeFirst)]
    [InlineData("middle", "middle", ActivityChildTimeRelation.FirstBeforeSecond)]
    [InlineData("first", "unknown", ActivityChildTimeRelation.Unspecified)]
    public void Children_relate_in_authored_order(string first, string second, ActivityChildTimeRelation expected)
    {
        var sequence = SequenceStructureTestServices.Sequence("first", "middle", "last");

        Assert.Equal(expected, _services.Structures.RelateChildren(sequence, first, second));
        Assert.True(_services.Structures.CompletesAfterItsChildren(sequence));
    }
}
