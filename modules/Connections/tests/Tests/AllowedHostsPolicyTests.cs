using Elsa.Connections.Core.Types;
using Xunit;

namespace Elsa.Connections.Tests;

public sealed class AllowedHostsPolicyTests
{
    [Fact]
    public void Any_AllowsEveryHost()
    {
        Assert.True(AllowedHostsPolicy.Any.Allows(new Uri("https://evil.example/x")));
    }

    [Fact]
    public void UserDeclared_Empty_RefusesEveryHost()
    {
        Assert.False(AllowedHostsPolicy.UserDeclared.Allows(new Uri("https://api.example/x")));
    }

    [Fact]
    public void Fixed_MatchesExactAndWildcardSuffix()
    {
        var policy = AllowedHostsPolicy.Fixed("api.example", "*.googleapis.com");
        Assert.True(policy.Allows(new Uri("https://api.example/v1")));
        Assert.True(policy.Allows(new Uri("https://www.googleapis.com/drive")));
        Assert.False(policy.Allows(new Uri("https://evil.example/x")));
    }

    [Fact]
    public void Wildcard_DoesNotMatchApexOrAdjacentSuffixes()
    {
        var policy = AllowedHostsPolicy.Fixed("*.example.com");
        Assert.True(policy.Allows(new Uri("https://api.example.com/v1")));
        Assert.False(policy.Allows(new Uri("https://example.com/v1")));
        Assert.False(policy.Allows(new Uri("https://evilexample.com/v1")));
        Assert.False(policy.Allows(new Uri("https://api.example.com.evil/v1")));
    }

    [Theory]
    [InlineData("api.example.com", "api.example.com", true)]
    [InlineData("*.example.com", "api.example.com", true)]
    [InlineData("*.example.com", "*.eu.example.com", true)]
    [InlineData("*.example.com", "example.com", false)]
    [InlineData("*.eu.example.com", "*.example.com", false)]
    [InlineData("api.example.com", "*.example.com", false)]
    public void A_policy_covers_only_hosts_it_allows_itself(string pattern, string other, bool covered)
    {
        Assert.Equal(covered, AllowedHostsPolicy.Fixed(pattern).Covers(AllowedHostsPolicy.Fixed(other)));
    }

    [Fact]
    public void A_policy_that_names_no_host_is_not_covered()
    {
        Assert.False(AllowedHostsPolicy.Fixed("api.example").Covers(AllowedHostsPolicy.UserDeclared));
        Assert.False(AllowedHostsPolicy.Fixed("api.example").Covers(AllowedHostsPolicy.Any));
    }
}
