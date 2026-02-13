using Microsoft.Playwright;

namespace Blazor.E2E.Testing.Infrastructure;

/// <summary>
/// Extension methods for Playwright types used in E2E tests.
/// </summary>
public static class PlaywrightExtensions
{
    /// <summary>
    /// Sets the <c>X-Test-Backend</c> header on browser context options
    /// so the YARP proxy routes requests to the correct <see cref="ServerInstance"/>.
    /// </summary>
    /// <param name="options">The browser context options to configure.</param>
    /// <param name="server">The server instance to route traffic to.</param>
    /// <returns>The same <paramref name="options"/> instance for chaining.</returns>
    public static BrowserNewContextOptions WithServerRouting(
        this BrowserNewContextOptions options, ServerInstance server)
    {
        options.ExtraHTTPHeaders = new Dictionary<string, string>
        {
            ["X-Test-Backend"] = server.Id
        };
        return options;
    }
}
