using Elsa.Primitives.Models;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// Spec 1256 FR-010: the catalog now fills in HTTP Endpoint's Start new workflows (off) and Supported methods (GET). A node
/// that carries those defaults maps as a node published before, without them: both wait for GET.
/// </summary>
public sealed class CatalogDefaultsMappingTests
{
    [Fact]
    public void A_send_http_request_with_the_catalogs_timeout_waits_as_long_as_one_without_it()
    {
        // Spec 1256 FR-002: the catalog's 00:01:00 reaches the kernel as a 60 second timeout, and a node published before,
        // without a Timeout, still takes the kernel's own 60 seconds.
        var withDefault = MapRegisteredHttp(Executable(SendHttp("send",
            [Literal("Url", "https://partner.example", "Uri"), Literal("Timeout", "00:01:00", "TimeSpan")])));
        var without = MapRegisteredHttp(Executable(SendHttp("send", [Literal("Url", "https://partner.example", "Uri")])));

        var bound = Assert.IsType<Native.LiteralBinding>(withDefault.Root.Inputs["Timeout"]).Value;
        Assert.True(BoundedTimeout.TryParse(bound, BoundedTimeout.OneDay, out var timeout));
        Assert.Equal(TimeSpan.FromSeconds(60), timeout);
        Assert.False(without.Root.Inputs.ContainsKey("Timeout"));
        Assert.Equal(60_000, without.Root.Hosted!.Background!.DefaultTimeoutMilliseconds);
    }

}
