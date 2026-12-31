using Xunit;

namespace Elsa.PacedCalls.Core.Tests;

public sealed class BackoffTests
{
    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    [InlineData(3, 30)]
    [InlineData(100_000, 30)]
    public void Delay_grows_by_the_factor_up_to_the_maximum(int step, int seconds)
    {
        var backoff = new Backoff(TimeSpan.FromSeconds(5), 2, TimeSpan.FromSeconds(30));

        Assert.Equal(TimeSpan.FromSeconds(seconds), backoff.Delay(step));
    }
}
