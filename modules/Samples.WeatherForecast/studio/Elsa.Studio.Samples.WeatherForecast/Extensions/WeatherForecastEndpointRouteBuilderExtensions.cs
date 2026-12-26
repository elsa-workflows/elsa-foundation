using Elsa.Studio.Samples.WeatherForecast.Models;
using Elsa.Studio.Samples.WeatherForecast.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Elsa.Studio.Samples.WeatherForecast.Extensions;

public static class WeatherForecastEndpointRouteBuilderExtensions
{
    public static IEndpointRouteBuilder MapWeatherForecastStudioSample(this IEndpointRouteBuilder endpoints)
    {
        var forecasts = endpoints.MapGroup("/_elsa/studio/samples/weather-forecast");
        forecasts.MapGet("", (WeatherForecastStore store) => store.List());
        forecasts.MapGet("{date}", (DateOnly date, WeatherForecastStore store) => OkOrNotFound(store.Find(date)));
        forecasts.MapPut("{date}", (DateOnly date, WeatherForecastUpdate update, WeatherForecastStore store) =>
            OkOrNotFound(store.ChangeSummary(date, update.Summary)));
        return endpoints;
    }

    private static IResult OkOrNotFound(WeatherForecastView? forecast) => forecast is null ? Results.NotFound() : Results.Ok(forecast);
}
