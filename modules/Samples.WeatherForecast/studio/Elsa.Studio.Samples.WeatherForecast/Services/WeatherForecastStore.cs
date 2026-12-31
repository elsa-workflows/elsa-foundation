using System.Collections.Concurrent;
using Elsa.Studio.Samples.WeatherForecast.Models;

namespace Elsa.Studio.Samples.WeatherForecast.Services;

/// <summary>Holds the sample's forecasts in memory. Changes are lost when the host restarts.</summary>
public sealed class WeatherForecastStore
{
    private readonly ConcurrentDictionary<DateOnly, WeatherForecastView> _forecasts = new(new WeatherForecastView[]
    {
        new(new DateOnly(2026, 6, 15), 21, "Mild"),
        new(new DateOnly(2026, 6, 16), 24, "Sunny"),
        new(new DateOnly(2026, 6, 17), 19, "Cloudy"),
        new(new DateOnly(2026, 6, 18), 17, "Rain"),
        new(new DateOnly(2026, 6, 19), 22, "Clear")
    }.ToDictionary(forecast => forecast.Date));

    public IReadOnlyCollection<WeatherForecastView> List() => _forecasts.Values.OrderBy(forecast => forecast.Date).ToList();

    public WeatherForecastView? Find(DateOnly date) => _forecasts.GetValueOrDefault(date);

    /// <summary>Returns the changed forecast, or <c>null</c> when there is none for that date.</summary>
    public WeatherForecastView? ChangeSummary(DateOnly date, string summary)
    {
        if (!_forecasts.TryGetValue(date, out var forecast))
            return null;
        return _forecasts[date] = forecast with { Summary = summary };
    }
}
