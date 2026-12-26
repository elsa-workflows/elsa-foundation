using Xunit;

namespace Elsa.Activities.Contracts.Tests;

public sealed class ActivityKeyRegistryTests
{
    private readonly ActivityKeyRegistry _keys = new([new ActivityKeyNamespace("event", false, false)]);

    [Fact]
    public void A_key_takes_at_most_256_bytes()
    {
        var longest = "event:" + new string('é', 125);

        Assert.NotNull(_keys.Find(longest));
        Assert.Null(_keys.Find(longest + "x"));
    }

    // SQL Server and MySQL take 'event:order ' for 'event:order'.
    [Fact]
    public void A_key_does_not_end_with_a_space() => Assert.Null(_keys.Find("event:order "));
}
