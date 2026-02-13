namespace AsyncStateApp.Services;

public interface IWeatherService
{
    Task<WeatherForecast[]> GetForecastsAsync();
}
