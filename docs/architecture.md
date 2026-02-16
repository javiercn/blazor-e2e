# Architecture

This document describes the internal architecture of `Blazor.E2E.Testing` — how the library injects test infrastructure into app processes, routes browser traffic, detects readiness, enables service overrides, controls async state, and captures test artifacts.

## Table of Contents

- [Injection Mechanism](#injection-mechanism)
- [YARP Proxy Routing](#yarp-proxy-routing)
- [Readiness Protocol](#readiness-protocol)
- [Service Override Protocol](#service-override-protocol)
- [Async State Control Protocol](#async-state-control-protocol)
- [Observability Pipeline](#observability-pipeline)

---

## Injection Mechanism

The library injects test infrastructure into app processes **without requiring any changes** to the application's source code or project file. This uses three mechanisms working together:

### 1. Source Generator (compile-time)

A Roslyn `IIncrementalGenerator` (`StartupHookGenerator`) emits two files into the consuming test project at compile time:

**`StartupHook.g.cs`** — A global-namespace `StartupHook` class with a `static void Initialize()` method. This method:
- Determines the test assembly's bin directory from `Assembly.GetExecutingAssembly().Location`
- Registers an `AssemblyLoadContext.Default.Resolving` handler that probes the test bin directory for missing assemblies
- This handler is critical: it makes the library DLL and its dependencies (YARP, Playwright, etc.) loadable inside the app process

**`HostingStartupAttribute.g.cs`** — Emits `[assembly: HostingStartup(typeof(TestReadinessHostingStartup))]`, making the test assembly discoverable as a hosting startup assembly.

The generator activates unconditionally — it only runs in projects that reference the `Blazor.E2E.Testing` NuGet package (which bundles the generator in `analyzers/dotnet/cs/`).

### 2. `DOTNET_STARTUP_HOOKS` (runtime, before Main)

When `ServerInstance` launches an app process, it sets:

```
DOTNET_STARTUP_HOOKS=<path-to-test-assembly.dll>
```

The .NET runtime loads the test assembly and invokes `StartupHook.Initialize()` **before `Main()` runs**. This registers the assembly resolver, ensuring all library types are loadable when the hosting startup activates.

### 3. `ASPNETCORE_HOSTINGSTARTUPASSEMBLIES` (runtime, during host build)

The environment variable:

```
ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=<TestAssemblyName>
```

tells ASP.NET Core to scan the test assembly for `[assembly: HostingStartup]` attributes. It discovers the source-generated attribute pointing to `TestReadinessHostingStartup`, which registers all app-side infrastructure services.

### Why this design?

The alternative — `DOTNET_ADDITIONAL_DEPS` + `DOTNET_SHARED_STORE` — only works for framework-dependent apps (ignored for self-contained deployments). Custom `AssemblyLoadContext` was rejected because types from separate ALCs aren't assignable to each other, breaking DI registration. The startup hook approach works universally and leverages the same pattern used by the ASP.NET Core team's internal E2E test infrastructure.

---

## YARP Proxy Routing

All browser traffic flows through a YARP reverse proxy running inside the test process. This provides:

- **Test isolation**: Each `ServerInstance` gets a unique ID; browser contexts are configured with `ExtraHTTPHeaders["X-Test-Backend"] = server.Id`
- **Multi-backend support**: Different service override configurations launch separate app processes, all accessible through the same proxy port
- **WebSocket support**: Playwright applies `ExtraHTTPHeaders` at the CDP level, which includes WebSocket upgrade requests — critical for Blazor Server's SignalR circuit

### How it works

```
Browser (Playwright)
  │
  │  GET /counter
  │  X-Test-Backend: a1b2c3d4
  │
  ▼
YARP Proxy (http://localhost:{dynamic-port})
  │
  │  RouteConfig:
  │    Match: Path = "{**catch-all}"
  │           Headers = [X-Test-Backend == "a1b2c3d4"]
  │    ClusterId = "a1b2c3d4"
  │
  │  ClusterConfig:
  │    ClusterId = "a1b2c3d4"
  │    Destination = http://localhost:{app-port}
  │
  ▼
App Process (http://localhost:{app-port})
```

`ServerFixture` manages an `InMemoryConfigProvider` and updates the YARP configuration whenever a `ServerInstance` is added or removed. The fixture runs on a dynamic port discovered via `TcpListener` on port 0.

The `WithServerRouting(server)` extension method on `BrowserNewContextOptions` sets the `X-Test-Backend` header. Since Playwright injects headers at the CDP level (not via middleware), they propagate to all request types including navigations, XHR, fetch, and WebSocket upgrades.

### Deduplication

`ServerFixture.StartServerAsync` deduplicates by computing a key from:
- App name (assembly name)
- Service override type and method (if any)
- Environment variables (sorted by key)

Same key = same running process. Different override configurations = separate processes, all routed through the same proxy.

---

## Readiness Protocol

Traditional E2E frameworks use polling (health-check loops, `Thread.Sleep`, or TCP probing) to detect when an app is ready. This library uses a **push-based callback** for deterministic readiness:

### Flow

```
1. ServerFixture creates a readiness TCS and a unique token
2. ServerFixture registers /_ready/{token} endpoint on the YARP proxy
3. ServerInstance sets E2E_READY_URL=http://localhost:{proxy-port}/_ready/{token}
4. App process starts
5. TestReadinessHostingStartup registers ReadinessNotificationService
6. ReadinessNotificationService hooks IHostApplicationLifetime.ApplicationStarted
7. When ApplicationStarted fires, the service POSTs to E2E_READY_URL
8. The /_ready/{token} endpoint completes the TCS
9. ServerInstance.LaunchAsync returns — app is ready
```

### Timeout safety net

If the app fails to call back within `ServerStartOptions.ReadinessTimeoutMs` (default: 60 seconds), `LaunchAsync` throws `TimeoutException`. The timeout is a safety net, not the primary mechanism — the push callback typically fires within 1–3 seconds.

### Parent process monitoring

`ParentProcessWatcher` (a `BackgroundService`) reads `TEST_PARENT_PID` from the environment and polls `Process.HasExited` every second. If the test process crashes or is killed, the app process self-terminates — preventing orphaned server processes.

---

## Service Override Protocol

Cross-process service overrides provide the equivalent of `WebApplicationFactory.ConfigureTestServices` for process-based testing. The mechanism uses the same `DiagnosticListener` pattern that ASP.NET Core's `WebApplicationFactory` uses internally.

### Test-side setup

```csharp
// 1. Define override method in test project
class TestOverrides
{
    public static void FakeWeather(IServiceCollection services)
    {
        services.AddSingleton<IWeatherService, FakeWeatherService>();
    }
}

// 2. Reference it when starting the server
_server = await _fixture.StartServerAsync<App>(options =>
{
    options.ConfigureServices<TestOverrides>(nameof(TestOverrides.FakeWeather));
});
```

### How it works

1. `ConfigureServices<T>(methodName)` captures the assembly-qualified type name of `T` and the method name
2. `ServerInstance` passes these as environment variables:
   - `E2E_TEST_SERVICES_TYPE` = assembly-qualified type name
   - `E2E_TEST_SERVICES_METHOD` = method name
3. `TestReadinessHostingStartup` reads these variables, resolves the type via `Type.GetType()` (succeeds because the startup hook's assembly resolver makes test types loadable), and finds the static method via reflection
4. A `TestServiceOverrideObserver` subscribes to `DiagnosticListener.AllListeners`
5. When the `"Microsoft.Extensions.Hosting"` listener fires a `"HostBuilding"` event with an `IHostBuilder`, the observer calls `hostBuilder.ConfigureServices()` with the resolved method
6. Because this runs **after** the app's own `ConfigureServices`, test registrations win via last-registration-wins DI semantics

### Why DiagnosticListener?

ASP.NET Core's `WebApplication.CreateBuilder()` emits `"HostBuilding"` and `"HostBuilt"` diagnostic events during host construction. This is the same mechanism `WebApplicationFactory` uses to inject test services into the host builder — it's the official extensibility point for modifying host configuration from external code.

---

## Async State Control Protocol

Testing streaming rendering (`[StreamRendering]`) and async data loading requires controlling **when** server-side data becomes available. Without this, tests must use fragile `Task.Delay` waits or retry loops.

### Components

| Component | Location | Role |
|---|---|---|
| `TestLockProvider` | App process (singleton) | `ConcurrentDictionary<string, TaskCompletionSource>` — named async gates |
| `TestSessionContext` | App process (scoped) | Holds session ID from `test-session-id` cookie |
| `TestInfrastructureStartupFilter` | App process (middleware) | Reads cookie → `TestSessionContext.Id`; handles `POST /_test/lock/release?key=...` |
| `TestLockClient` | Test process | Manages session and lock lifecycle |
| `AsyncLock` | Test process | `IAsyncDisposable` that releases a lock via HTTP POST on disposal |

### Flow

```
Test Side                              App Side
────────                              ────────

1. TestLockClient.CreateAsync()
   → generates sessionId
   → sets test-session-id cookie

2. locks.Lock("weather-data")
   → creates AsyncLock with
     key = "{sessionId}:weather-data"

3. page.GotoAsync("/weather")  ──────▶  4. Request arrives
                                           Middleware reads cookie
                                           → TestSessionContext.Id = sessionId

                                        5. LockableWeatherService
                                           (service override) calls:
                                           TestLockProvider.WaitOn(
                                             "{sessionId}:weather-data")
                                           → blocks on TCS

6. Verify loading state
   (data hasn't arrived)

7. await using block ends
   → AsyncLock.DisposeAsync()
   → HTTP POST to app:
     /_test/lock/release?key=
     {sessionId}:weather-data  ──────▶  8. Middleware calls
                                           TestLockProvider.Release(key)
                                           → TCS completes
                                           → data flows to page

9. Verify data state
```

### Why HTTP POST (not Playwright JavaScript)?

The lock release uses a direct `HttpClient` POST to the app's URL (bypassing the browser) because JavaScript execution is blocked during Blazor streaming navigation. The page is still receiving streamed HTML chunks and cannot execute `page.EvaluateAsync()`. The HTTP POST goes directly to the app process, completing the `TaskCompletionSource` and allowing data to flow.

### Race safety

`TestLockProvider.Release(key)` is race-safe: if `Release` is called before `WaitOn`, it pre-creates a completed TCS. The subsequent `WaitOn` call returns immediately. This handles the case where the HTTP POST arrives before the service override calls `WaitOn`.

### Session isolation

Lock keys use `{sessionId}:{lockName}` format. Each `TestLockClient.CreateAsync()` generates a unique session ID, ensuring concurrent tests don't interfere with each other's locks.

---

## Observability Pipeline

The library provides always-on Playwright tracing with conditional artifact retention — traces are saved on failure and discarded on success, with minimal overhead (~60-90KB per trace).

### Components

| Component | Role |
|---|---|
| `TracingSession` | Manages Playwright trace lifecycle; conditional save/discard based on test outcome |
| `TracedContext` | Wraps `IBrowserContext` + `TracingSession` into one `IAsyncDisposable` |
| `NewTracedContextAsync` | Convenience extension on `BrowserTest` — creates context with routing, artifacts, and tracing |
| `WithArtifacts` | Extension on `BrowserNewContextOptions` — configures video recording dir when `PLAYWRIGHT_RECORD_VIDEO=1` |

### Tracing lifecycle

```
1. TracingSession.StartAsync()
   → Directory.CreateDirectory(artifactDir)
   → context.Tracing.StartAsync(screenshots, snapshots, sources)

2. Test runs...

3. TracingSession.DisposeAsync()
   → Read TestContext.Current.TestState

   If TestState is null or Failed:
     → context.Tracing.StopAsync(path: trace.zip)
     → Print artifact paths to console
   
   If TestState is Passed or Skipped:
     → context.Tracing.StopAsync() — discard
     → Delete video files (if recording)
     → Remove empty artifact directory
```

### TestState availability

xUnit V3's `TestContext.Current.TestState` is only populated during the `CleaningUp` lifecycle phase (i.e., during `IAsyncLifetime.DisposeAsync` of the test class). When `TracingSession` is disposed via `await using` inside the test method body, `TestState` is `null` — the session conservatively saves artifacts. For optimal discard behavior, use the tracing in the `DisposeAsync` lifecycle (e.g., via `NewTracedContextAsync` in `InitializeAsync`).

### Video recording

Video recording is opt-in via the `PLAYWRIGHT_RECORD_VIDEO=1` environment variable:

```bash
PLAYWRIGHT_RECORD_VIDEO=1 dotnet test
```

When enabled:
- `WithArtifacts()` sets `RecordVideoDir` on the context options
- `TracingSession.DisposeAsync()` calls `context.CloseAsync()` to flush video files to disk
- On test pass, video files are deleted; on failure, they're retained alongside the trace

### Artifact directory structure

```
test-artifacts/
└── MyTestClass.MyTestMethod/
    ├── trace.zip        # Playwright trace (always on failure)
    └── video-*.webm     # Video (only when PLAYWRIGHT_RECORD_VIDEO=1)
```

The directory name is derived from `TestContext.Current.Test.TestDisplayName` and sanitized for filesystem safety via `SanitizeFileName`.

---

## Resource Lock (Prerendering Verification)

`ResourceLock` enables prerendering verification by intercepting browser resource requests via Playwright's route interception API.

### How it works

```
1. ResourceLock.CreateAsync(page, /blazor\.web.*\.js/)
   → page.RouteAsync(pattern, handler)
   → handler captures the IRoute when matched

2. page.GotoAsync(url, WaitUntil.Commit)
   → page receives HTML (SSR content renders)
   → browser requests blazor.web.js
   → route handler intercepts, holds the request

3. ResourceLock.WaitForRequestAsync()
   → TCS completes (request is held)

4. Assert SSR content (Blazor hasn't started)

5. ResourceLock.ReleaseAsync()
   → route.ContinueAsync() — script loads
   → Blazor boots, components become interactive

6. Assert interactive state
```

The regex pattern (`blazor\.web.*\.js`) is necessary because .NET 10 fingerprints static assets — `blazor.web.js` becomes `blazor.web.<hash>.js` in production builds.
