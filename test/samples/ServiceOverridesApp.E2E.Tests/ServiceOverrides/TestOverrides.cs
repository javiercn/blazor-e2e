using Microsoft.Extensions.DependencyInjection;
using ServiceOverridesApp.Services;

namespace ServiceOverridesApp.E2E.Tests.ServiceOverrides;

// Static method service override (WAF-like pattern).
// Registered via options.ConfigureServices<TestOverrides>(nameof(TestOverrides.FakeWeather))
// which sends the class + method name as env vars to the app process.
// The hosting startup uses reflection to find and invoke the specified method.
class TestOverrides
{
    public static void FakeWeather(IServiceCollection services)
    {
        // Last-registration-wins: this replaces the app's DefaultWeatherService
        services.AddSingleton<IWeatherService, FakeWeatherService>();
    }
}
