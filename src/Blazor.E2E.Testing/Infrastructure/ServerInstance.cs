using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Blazor.E2E.Testing.Infrastructure;

/// <summary>
/// Represents a running app instance started via
/// <see cref="ServerFixture{TTestAssembly}.StartServerAsync{TApp}"/>.
/// Each instance has a unique <see cref="Id"/> used for YARP proxy routing
/// via the <c>X-Test-Backend</c> header.
/// </summary>
/// <remarks>
/// Disposing a <see cref="ServerInstance"/> kills the app process and unregisters
/// it from the proxy. Instances are typically disposed by the <see cref="ServerFixture{TTestAssembly}"/>
/// when the collection is torn down, but tests can also dispose them early for
/// explicit lifecycle control.
/// </remarks>
public class ServerInstance : IAsyncDisposable
{
    private Process? _process;
    private readonly string _proxyUrl;
    private readonly Action<string>? _onDisposed;

    /// <summary>
    /// Unique identifier for this server instance (used for <c>X-Test-Backend</c> header).
    /// </summary>
    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// The app name (matches the key in the E2E manifest).
    /// </summary>
    public string AppName { get; }

    /// <summary>
    /// Direct URL of the app process (random port, localhost).
    /// </summary>
    public string AppUrl { get; private set; } = "";

    /// <summary>
    /// Public-facing URL from the manifest (for OAuth redirect URIs, etc.).
    /// </summary>
    public string? PublicUrl { get; private set; }

    /// <summary>
    /// URL that tests should navigate to. Always routes through the proxy.
    /// Tests must set <c>ExtraHTTPHeaders["X-Test-Backend"] = Id</c> to reach this instance.
    /// </summary>
    public string TestUrl => _proxyUrl;

    internal string Key { get; }

    internal ServerInstance(string appName, string key, string proxyUrl, Action<string>? onDisposed)
    {
        AppName = appName;
        Key = key;
        _proxyUrl = proxyUrl;
        _onDisposed = onDisposed;
    }

    internal async Task LaunchAsync(
        E2EAppEntry appEntry,
        ServerStartOptions options,
        string testAssemblyLocation,
        string testAssemblyName,
        string readyUrl,
        Task readySignal)
    {
        var port = GetAvailablePort();
        AppUrl = $"http://localhost:{port}";
        PublicUrl = appEntry.PublicUrl;

        ProcessStartInfo startInfo;

        if (appEntry.Published is not null)
        {
            startInfo = CreatePublishedStartInfo(appEntry);
        }
        else if (appEntry.ProjectPath is not null)
        {
            startInfo = new ProcessStartInfo("dotnet",
                $"run --no-launch-profile --project \"{appEntry.ProjectPath}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
        }
        else
        {
            throw new InvalidOperationException(
                $"App '{AppName}' has no projectPath or published info in the manifest.");
        }

        // Inject E2E test infrastructure
        startInfo.Environment["ASPNETCORE_URLS"] = AppUrl;
        startInfo.Environment["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = testAssemblyName;
        startInfo.Environment["DOTNET_STARTUP_HOOKS"] = testAssemblyLocation;
        startInfo.Environment["TEST_PARENT_PID"] = Environment.ProcessId.ToString();
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";

        // Readiness callback: the app POSTs to this URL when ApplicationStarted fires
        startInfo.Environment["E2E_READY_URL"] = readyUrl;

        // Service override: static method pattern (WAF-like)
        if (options.ServiceOverrideTypeName is not null)
        {
            startInfo.Environment["E2E_TEST_SERVICES_TYPE"] = options.ServiceOverrideTypeName;
            startInfo.Environment["E2E_TEST_SERVICES_METHOD"] = options.ServiceOverrideMethodName;
        }

        // Manifest-defined environment variables
        foreach (var (key, value) in appEntry.EnvironmentVariables)
        {
            startInfo.Environment[key] = value;
        }

        // User-specified environment variables (override manifest ones)
        foreach (var (key, value) in options.EnvironmentVariables)
        {
            startInfo.Environment[key] = value;
        }

        _process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start process for '{AppName}'.");

        _ = DrainStreamAsync(_process.StandardOutput, $"[{AppName}:{Id}] ");
        _ = DrainStreamAsync(_process.StandardError, $"[{AppName}:{Id} ERR] ");

        // Wait for the app to signal readiness via the callback, with timeout as fallback.
        // Also monitor for early process exit to fail fast with diagnostics.
        var timeoutTask = Task.Delay(options.ReadinessTimeoutMs);
        var processExitTask = _process.WaitForExitAsync();
        var completed = await Task.WhenAny(readySignal, timeoutTask, processExitTask);

        if (completed == processExitTask)
        {
            throw new InvalidOperationException(
                $"App '{AppName}' process exited with code {_process.ExitCode} before signaling readiness. " +
                $"Project: {appEntry.ProjectPath ?? "(published)"}. " +
                $"Check the [ERR] output above for details.");
        }

        if (completed == timeoutTask)
        {
            throw new TimeoutException(
                $"App '{AppName}' did not signal readiness within {options.ReadinessTimeoutMs}ms. " +
                $"Process still running: {!_process.HasExited}. " +
                $"Project: {appEntry.ProjectPath ?? "(published)"}.");
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _onDisposed?.Invoke(Key);

        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        _process?.Dispose();
    }

    internal static string ComputeKey(string appName, ServerStartOptions options)
    {
        var sb = new StringBuilder(appName);

        if (options.ServiceOverrideTypeName is not null)
        {
            sb.Append('|').Append(options.ServiceOverrideTypeName);
            sb.Append(':').Append(options.ServiceOverrideMethodName);
        }

        foreach (var kvp in options.EnvironmentVariables.OrderBy(x => x.Key))
        {
            sb.Append('|').Append(kvp.Key).Append('=').Append(kvp.Value);
        }

        return sb.ToString();
    }

    static ProcessStartInfo CreatePublishedStartInfo(E2EAppEntry appEntry)
    {
        var published = appEntry.Published!;
        var e2eAppsDir = Path.Combine(AppContext.BaseDirectory, "e2e-apps");
        var workingDir = Path.Combine(e2eAppsDir, published.WorkingDirectory);

        var fileName = published.Executable == "dotnet"
            ? "dotnet"
            : Path.Combine(workingDir, published.Executable);

        return new ProcessStartInfo(fileName, published.Args)
        {
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
    }

    static int GetAvailablePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    static async Task DrainStreamAsync(StreamReader reader, string prefix)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                Console.WriteLine($"{prefix}{line}");
            }
        }
        catch
        {
            // Process exited
        }
    }
}
