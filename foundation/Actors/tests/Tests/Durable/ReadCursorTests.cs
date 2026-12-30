using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

public sealed class ReadCursorTests
{
    [Fact]
    public void A_park_selection_works_across_host_builds_only_for_the_issuing_tenant()
    {
        // Generating this selection with the reader would hide changes to key derivation between builds.
        const string selection = "OxoXXkzS07gFrrHIgt3RE8gUm4oAaTGbPCXDUj97SkzIMqX1fptHIALD/O0=";
        var cursor = new ActorIssuer(new byte[32], 8).CreateReadCursor();

        Assert.Equal(new FoundationParkMark(23, 1000), RootSelection.OpenPark(cursor, selection, "tenant", "actor"));
        Assert.Null(RootSelection.OpenPark(cursor, selection, "other", "actor"));
    }
}
