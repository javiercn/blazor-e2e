# Architecture

This document describes the internal architecture of `Blazor.E2E.Testing` — how the library injects test infrastructure into app processes, routes browser traffic, detects readiness, enables service overrides, controls async state, and captures test artifacts.

## Table of Contents

- [Overview](#overview)
- [Injection](#injection)
- [Routing](#routing)
- [Readiness](#readiness)
- [Service Overrides](#service-overrides)
- [Async State Control](#async-state-control)
- [Observability](#observability)
- [Resource Lock](#resource-lock)

---

## Overview

The library launches Blazor apps as real child processes — using `dotnet run` or a published executable — and drives them through a real browser via Playwright. A YARP reverse proxy inside the test process multiplexes all app instances behind a single port, routing requests by header. Test infrastructure is injected into app processes through startup hooks and hosting startup assemblies, requiring no changes to the application's source code.

```mermaid
graph TD
    subgraph test["Test Process"]
        XT["xUnit V3"] --> PW["Playwright"]
        PW --> SF["ServerFixture<br/>(YARP Proxy)"]
    end

    SF -->|"launch + route by<br/>X-Test-Backend header"| app1
    SF -->|"launch + route by<br/>X-Test-Backend header"| app2
    app1 -.->|"POST /_ready"| SF
    app2 -.->|"POST /_ready"| SF

    subgraph app1["App Process (default)"]
        K1["Kestrel"]
        INJ1["Injected Infrastructure"]
    end

    subgraph app2["App Process (overrides)"]
        K2["Kestrel"]
        INJ2["Injected Infrastructure"]
    end
```

---

## Injection

The library registers test services — readiness notifications, parent process monitoring, async locks, and service override observers — into the app process without modifying the application's source code or project file. Three mechanisms work together at compile-time and runtime.

```mermaid
sequenceDiagram
    participant Gen as Source Generator<br/>(compile-time)
    participant RT as .NET Runtime
    participant App as App Process
    participant ASP as ASP.NET Core

    Gen->>Gen: Emit StartupHook.g.cs<br/>+ HostingStartupAttribute.g.cs

    Note over RT,App: DOTNET_STARTUP_HOOKS = test-assembly.dll
    RT->>App: Load test assembly, call StartupHook.Initialize()
    App->>App: Register assembly resolver<br/>(probes test bin dir)

    Note over ASP: ASPNETCORE_HOSTINGSTARTUPASSEMBLIES = TestAssembly
    ASP->>ASP: Discover [HostingStartup] attribute
    ASP->>App: TestReadinessHostingStartup.Configure()<br/>registers all test infrastructure services
```

### The three layers

| Layer | When | What |
|---|---|---|
| **Source Generator** | Compile-time | Emits a `StartupHook` class (assembly resolver) and a `[HostingStartup]` attribute into the test project |
| **`DOTNET_STARTUP_HOOKS`** | Before `Main()` | The runtime loads the test assembly and calls `StartupHook.Initialize()`, registering an `AssemblyLoadContext.Default.Resolving` handler that makes library types loadable inside the app |
| **`ASPNETCORE_HOSTINGSTARTUPASSEMBLIES`** | During host build | ASP.NET Core discovers the generated `[HostingStartup]` attribute and calls `TestReadinessHostingStartup`, which registers readiness, process watching, locks, and override infrastructure |

---

## Routing

All browser traffic flows through a YARP reverse proxy running inside the test process. Each `ServerInstance` gets a unique ID, and when creating a browser context, `WithServerRouting(server)` sets `ExtraHTTPHeaders["X-Test-Backend"]` to that ID. YARP matches the header value to a cluster and routes the request to the correct backend. This allows multiple app configurations — default services, mocked services, different environments — to run simultaneously behind a single port. This is important because the app might require specific ports when interacting with external systems (like OAuth callbacks).

```mermaid
flowchart TD
    B["Playwright Browser"]

    B -->|"GET /counter<br/>X-Test-Backend: abc123"| YARP

    subgraph test["Test Process"]
        YARP{"YARP Proxy<br/>localhost:dynamic-port"}
    end

    YARP -->|"header = abc123<br/>→ cluster abc123"| K1
    YARP -->|"header = def456<br/>→ cluster def456"| K2

    subgraph app1["App (default)"]
        K1["localhost:port-1"]
    end

    subgraph app2["App (FakeWeather)"]
        K2["localhost:port-2"]
    end
```

Headers are used to make sure that the URL doesn't change. Playwright injects `ExtraHTTPHeaders` at the CDP level, which means they propagate to navigations, XHR, fetch, and WebSocket upgrade requests. This is important to keep the test setup as close to the running application as possible.

`ServerFixture` deduplicates app instances by computing a key from the app name, override configuration, and environment variables. Identical configurations reuse a running process rather than launching duplicates.

---

## Readiness

The library uses a push-based callback for readiness detection. When `ServerFixture` launches an app, it creates a `TaskCompletionSource`, registers a `/_ready/{token}` endpoint on the proxy, and passes the callback URL to the app via the `E2E_READY_URL` environment variable. Inside the app, `ReadinessNotificationService` hooks `IHostApplicationLifetime.ApplicationStarted` and POSTs to that URL when the host is ready. The `TaskCompletionSource` completes and `LaunchAsync` returns.

```mermaid
sequenceDiagram
    participant SF as ServerFixture
    participant SI as ServerInstance
    participant App as App Process
    participant RNS as ReadinessNotification<br/>Service

    SF->>SF: Create TCS + unique token
    SF->>SF: Register /_ready/{token} endpoint
    SF->>SI: Launch(E2E_READY_URL=.../_ready/{token})
    SI->>App: dotnet run (with env vars)
    App->>RNS: IHostApplicationLifetime.ApplicationStarted fires
    RNS->>SF: POST /_ready/{token}
    SF->>SF: TCS completes
    SF-->>SI: App is ready
    SI-->>SF: LaunchAsync returns
```

The callback typically fires within 1–3 seconds. A configurable timeout (default: 60s) acts as a safety net.

`ParentProcessWatcher` runs as a `BackgroundService` inside the app and monitors the test process PID via `Process.HasExited`. If the test process crashes or is killed, the app self-terminates to prevent orphaned processes.

---

## Service Overrides

Service overrides allow tests to replace DI registrations in the app process. When a test calls `ConfigureServices<T>(methodName)`, the library captures the assembly-qualified type name and method name, then passes them to the app process as environment variables (`E2E_TEST_SERVICES_TYPE` and `E2E_TEST_SERVICES_METHOD`).

Inside the app, `TestReadinessHostingStartup` resolves the override. It first queries a source-generated `ServiceOverrideResolver` — emitted by the Roslyn generator into the test assembly — which maps type+method pairs to direct delegate calls without reflection. If the generated resolver does not cover the requested override, it falls back to resolving the type via `Type.GetType()` and finding the method via reflection.

A `TestServiceOverrideObserver` subscribes to `DiagnosticListener.AllListeners` and intercepts the `"HostBuilding"` diagnostic event emitted by `WebApplication.CreateBuilder()`. When the event fires, the observer calls `hostBuilder.ConfigureServices()` with the resolved method. Because this runs after the app's own registrations, test registrations win via last-registration-wins DI semantics.

```mermaid
sequenceDiagram
    participant Test as Test Code
    participant SI as ServerInstance
    participant App as App Process
    participant DL as DiagnosticListener<br/>"Microsoft.Extensions.Hosting"
    participant HB as IHostBuilder

    Test->>SI: ConfigureServices<TestOverrides>("FakeWeather")
    SI->>App: Launch with E2E_TEST_SERVICES_TYPE<br/>+ E2E_TEST_SERVICES_METHOD

    Note over App: TestReadinessHostingStartup resolves override<br/>via source-generated resolver (reflection fallback)

    App->>DL: TestServiceOverrideObserver subscribes
    DL->>HB: "HostBuilding" event fires
    HB->>HB: hostBuilder.ConfigureServices()<br/>→ FakeWeather(services)

    Note over HB: Last-registration-wins:<br/>test registrations override app defaults
```

---

## Async State Control

Blazor streaming rendering (`[StreamRendering]`) sends initial HTML immediately, then patches the DOM when async data arrives. The library provides named async gates via `TestLockProvider` — a `ConcurrentDictionary<string, TaskCompletionSource>` — that let the test control exactly when data becomes available.

`TestLockClient` creates a lock with a key derived from the session ID and a name (e.g., `{sessionId}:weather-data`). When the app-side service override calls `TestLockProvider.WaitOn(key)`, it blocks on the `TaskCompletionSource`. The test can assert the loading state, then dispose the `AsyncLock`, which sends a direct `HttpClient` POST to `/_test/lock/release?key=...` on the app. The middleware calls `TestLockProvider.Release(key)`, completing the TCS and allowing data to flow.

```mermaid
sequenceDiagram
    participant Test as Test
    participant Lock as TestLockClient
    participant Browser as Playwright
    participant App as App Process
    participant TLP as TestLockProvider

    Test->>Lock: Lock("weather-data")
    Lock->>Lock: Create AsyncLock<br/>key = {session}:weather-data

    Test->>Browser: page.GotoAsync("/weather")
    Browser->>App: GET /weather (with session cookie)
    App->>TLP: WaitOn("{session}:weather-data")
    Note over TLP: Blocks on TCS — data is held

    Test->>Test: Assert loading state ✓

    Test->>Lock: Dispose AsyncLock
    Lock->>App: POST /_test/lock/release?key=...
    App->>TLP: Release → TCS completes
    Note over App: Data flows → page updates

    Test->>Test: Assert loaded state ✓
```

The lock release uses an HTTP POST rather than Playwright JavaScript because during Blazor streaming navigation, the browser is receiving chunked HTML and JavaScript execution via `page.EvaluateAsync()` is blocked. The HTTP POST bypasses the browser and completes the `TaskCompletionSource` server-side.

`TestLockProvider.Release(key)` is idempotent: if called before `WaitOn`, it pre-creates a completed TCS, so the subsequent `WaitOn` returns immediately. Lock keys use `{sessionId}:{lockName}` format, ensuring concurrent tests do not interfere with each other.

---

## Observability

The library provides always-on Playwright tracing with conditional artifact retention. `TracingSession` starts a trace (capturing screenshots, snapshots, and sources) at the beginning of each test and checks `TestContext.Current.TestState` during cleanup. On failure (or when `TestState` is null), the trace and any video recordings are saved; on pass, they are discarded.

```mermaid
flowchart TD
    Start["TracingSession.StartAsync()"]
    Start -->|"screenshots + snapshots + sources"| Run["Test Runs"]
    Run --> Dispose["TracingSession.DisposeAsync()"]
    Dispose --> Check{"TestState?"}

    Check -->|"Failed or null"| Save["Save trace.zip + video<br/>Print artifact paths"]
    Check -->|"Passed / Skipped"| Discard["Discard trace<br/>Delete video<br/>Remove empty dir"]
```

xUnit V3 populates `TestContext.Current.TestState` during the `CleaningUp` lifecycle phase (`IAsyncLifetime.DisposeAsync`). If the tracing session is disposed inside the test method body, `TestState` is null and the session conservatively saves. `NewTracedContextAsync` manages the lifecycle automatically for optimal discard-on-pass behavior.

Video recording is opt-in via the `PLAYWRIGHT_RECORD_VIDEO=1` environment variable. When enabled, videos are flushed on context close and subject to the same retain/discard logic.

```
test-artifacts/
└── MyTestClass.MyTestMethod/
    ├── trace.zip        # Playwright trace (on failure)
    └── video-*.webm     # Video (when recording enabled + failure)
```

---

## Resource Lock

`ResourceLock` enables prerendering verification by intercepting browser resource requests via Playwright's route interception API. It registers a route handler that matches a URL pattern (e.g., `blazor\.web.*\.js`) and holds the matched request.

The test navigates to a page with `WaitUntil.Commit`, which delivers the SSR HTML but triggers a request for the Blazor framework script. The route handler intercepts and holds that request, freezing the page in its prerendered state. The test can assert SSR content, then call `ReleaseAsync()` to continue the request, allowing the script to load and Blazor to boot.

```mermaid
sequenceDiagram
    participant Test as Test
    participant RL as ResourceLock
    participant Page as Playwright Page
    participant Browser as Browser

    Test->>RL: CreateAsync(page, /blazor\.web.*\.js/)
    RL->>Page: page.RouteAsync(pattern, intercept)

    Test->>Page: page.GotoAsync(url, WaitUntil.Commit)
    Browser->>Browser: Receive HTML (SSR renders)
    Browser->>RL: Request blazor.web.js → intercepted, held

    Test->>Test: Assert SSR content ✓<br/>(Blazor hasn't booted)

    Test->>RL: ReleaseAsync()
    RL->>Browser: route.ContinueAsync()
    Browser->>Browser: Script loads → Blazor boots

    Test->>Test: Assert interactive state ✓
```

The regex pattern `blazor\.web.*\.js` accounts for .NET 10's static asset fingerprinting, where `blazor.web.js` becomes `blazor.web.<hash>.js` in published output.
