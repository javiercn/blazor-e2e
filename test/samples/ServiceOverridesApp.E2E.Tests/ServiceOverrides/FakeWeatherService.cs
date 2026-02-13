using ServiceOverridesApp.Services;

namespace ServiceOverridesApp.E2E.Tests.ServiceOverrides;

class FakeWeatherService : IWeatherService
{
    public Task<WeatherForecast[]> GetForecastsAsync()
    {
        return Task.FromResult(new[]
        {
            new WeatherForecast
            {
                Date = new DateOnly(2025, 1, 1),
                TemperatureC = 42,
                Summary = "TestWeather"
            }
        });
    }
}
