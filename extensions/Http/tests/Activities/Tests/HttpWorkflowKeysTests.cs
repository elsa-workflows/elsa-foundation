using Elsa.Activities.Http.Routing;
using Xunit;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpWorkflowKeysTests
{
    [Fact]
    public void A_path_too_long_for_a_key_is_hashed()
    {
        var key = HttpWorkflowKeys.Literal("GET", new string('a', 249));

        Assert.StartsWith("http:GET:{#", key, StringComparison.Ordinal);
        Assert.NotEqual(key, HttpWorkflowKeys.Literal("GET", new string('a', 250)));
    }

    [Fact]
    public void A_path_that_fits_stays_readable() =>
        Assert.Equal("http:GET:" + new string('a', 247), HttpWorkflowKeys.Literal("GET", new string('a', 247)));
}
