using Elsa.Activities.Http.Receiving;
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

    // An open route, or one with another policy, must never resume a run that waits on a protected endpoint.
    [Theory]
    [InlineData(6)]
    [InlineData(300)]
    public void Each_protection_of_a_route_has_its_own_key(int length)
    {
        var route = new string('a', length);
        HttpEndpointProtection?[] protections = [null, new(null), new("clerks"), new("managers"), new("clerks]:orders"), new(new string('p', 300))];

        var keys = protections.Select(protection => HttpWorkflowKeys.Literal("GET", route, protection)).ToArray();

        Assert.Distinct(keys);
        Assert.All(keys, key => Assert.True(ActivityKeyRegistry.Fits(key)));
        Assert.Equal(HttpWorkflowKeys.Literal("GET", route), keys[0]);
    }

    [Fact]
    public void A_protected_route_stays_readable() =>
        Assert.Equal("http:GET[order-clerks]:orders", HttpWorkflowKeys.Literal("GET", "orders", new HttpEndpointProtection("order-clerks")));
}
