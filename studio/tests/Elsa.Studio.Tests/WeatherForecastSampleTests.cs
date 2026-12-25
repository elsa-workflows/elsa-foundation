using Elsa.Studio.Samples.WeatherForecast.Services;

namespace Elsa.Studio.Tests;

public sealed class WeatherForecastSampleTests
{
    private static readonly DateOnly FirstDay = new(2026, 6, 15);
    private readonly WeatherForecastStore _store = new();

    [Fact]
    public void ChangeSummary_ChangesOnlyThatForecast()
    {
        var before = _store.List();

        var changed = _store.ChangeSummary(FirstDay, "Windy");

        Assert.Equal("Windy", changed?.Summary);
        Assert.Equal(changed, _store.Find(FirstDay));
        Assert.Equal(before.Skip(1), _store.List().Skip(1));
    }

    [Fact]
    public void ChangeSummary_ReturnsNull_WhenThereIsNoForecast()
    {
        Assert.Null(_store.ChangeSummary(FirstDay.AddYears(1), "Windy"));
        Assert.Equal(5, _store.List().Count);
    }
}
