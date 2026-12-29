using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed class ReadCursorTests
{
    [Fact]
    public void A_store_can_still_open_a_park_selection_issued_before_the_worker_move()
    {
        // Captured from the previous cursor factory with this test issuer, tenant and actor.
        const string selection = "OxoXXkzS07gFrrHIgt3RE8gUm4oAaTGbPCXDUj97SkzIMqX1fptHIALD/O0=";
        var cursor = new RootIssuer(new byte[32], 8).CreateReadCursor();

        Assert.Equal(new FoundationParkMark(23, 1000), RootSelection.OpenPark(cursor, selection, "tenant", "actor"));
        Assert.Null(RootSelection.OpenPark(cursor, selection, "other", "actor"));
    }
}
