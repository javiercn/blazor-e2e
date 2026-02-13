namespace ServiceOverridesApp.Services;

public interface IWeatherService
{
    Task<WeatherForecast[]> GetForecastsAsync();
}
