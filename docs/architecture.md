# Architecture

`Blazor.E2E.Testing` runs your Blazor app as a real process — the same process, with the same host, middleware pipeline, and static assets you ship to production — and tests it through a real browser. No in-memory server. No synthetic host. No shortcuts that let bugs slip past.

This document explains **how** and, more importantly, **why**.

## Table of Contents

- [Philosophy](#philosophy)
- [High-Level Overview](#high-level-overview)
- [Injection: Zero App Changes](#injection-zero-app-changes)
- [Routing: YARP Reverse Proxy](#routing-yarp-reverse-proxy)
- [Readiness: Push, Don't Poll](#readiness-push-dont-poll)
- [Service Overrides: Cross-Process DI](#service-overrides-cross-process-di)
- [Async State Control: Deterministic Timing](#async-state-control-deterministic-timing)
- [Observability: Fail-Only Artifacts](#observability-fail-only-artifacts)
- [Resource Lock: Prerendering Verification](#resource-lock-prerendering-verification)

---

## Philosophy

Every design decision follows from one conviction: **E2E tests must exercise the same code path your users hit**.

In-memory test servers (`WebApplicationFactory`, `TestServer`) are invaluable for integration testing, but they bypass process startup, static asset serving, environment variable resolution, hosting startup assemblies, and the published output layout. Bugs that live in those gaps — the Kestrel configuration that only breaks under real binding, the startup hook that fails in a self-contained deployment, the static asset fingerprinting that 404s after publish — survive integration tests and surface in production.

This library's approach is:

1. **Real process** — `dotnet run` or published executable, same as production
2. **Real browser** — Playwright drives Chromium, Firefox, or WebKit
3. **Zero app changes** — No test-specific code in the application project
4. **Deterministic** — Push-based readiness, explicit async gates, no polling or sleep
5. **Isolated** — YARP header routing lets multiple server configurations share one proxy
6. **Observable** — Always-on tracing, fail-only artifact retention

---

## High-Level Overview

```mermaid
graph LR
    subgraph test["Test Process"]
        XT["xUnit V3"]
        PW["Playwright"]
        SF["ServerFixture"]
        YARP["YARP Proxy"]
    end

    subgraph app1["App Process (default)"]
        K1["Kestrel"]
        INJ1["Injected Infrastructure"]
    end

    subgraph app2["App Process (overrides)"]
        K2["Kestrel"]
        INJ2["Injected Infrastructure"]
    end

    XT --> PW
    PW -->|"X-Test-Backend: id1"| YARP
    YARP -->|"route by header"| K1
    YARP -->|"route by header"| K2
    SF -->|"launch + env vars"| app1
    SF -->|"launch + env vars"| app2
    INJ1 -->|"POST /_ready"| SF
    INJ2 -->|"POST /_ready"| SF

    style test fill:#1a1a2e,stroke:#4a90d9,color:#e0e0e0
    style app1 fill:#1a2e1a,stroke:#5cb85c,color:#e0e0e0
    style app2 fill:#1a2e1a,stroke:#5cb85c,color:#e0e0e0
```

The test process owns the browser and a YARP reverse proxy. App processes are launched as child processes with environment variables that inject test infrastructure — no source changes required. Each app process calls back when ready, and the proxy routes browser traffic by header.

---

## Injection: Zero App Changes

**Problem**: How do you register test services (readiness notifications, parent process monitoring, async locks) into an app process you don't control?

**Solution**: Three mechanisms, layered at compile-time and runtime, that together achieve zero-touch injection.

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
| **Source Generator** | Compile-time | Emits `StartupHook` class (assembly resolver) and `[HostingStartup]` attribute into the test project |
| **`DOTNET_STARTUP_HOOKS`** | Before `Main()` | Runtime loads test assembly and calls `StartupHook.Initialize()`, registering an `AssemblyLoadContext.Default.Resolving` handler that makes library types loadable inside the app |
| **`ASPNETCORE_HOSTINGSTARTUPASSEMBLIES`** | During host build | ASP.NET Core discovers the generated `[HostingStartup]` attribute and calls `TestReadinessHostingStartup`, which registers readiness, process watching, locks, and override infrastructure |

### Why not the alternatives?

- **`DOTNET_ADDITIONAL_DEPS` + `DOTNET_SHARED_STORE`** — Ignored for self-contained deployments. Only works for framework-dependent apps.
- **Custom `AssemblyLoadContext`** — Types loaded in separate ALCs aren't assignable to each other, breaking DI registration (`IServiceCollection.AddSingleton<T>` fails across ALC boundaries).
- **Startup hooks** — Work universally (framework-dependent and self-contained), use the same pattern as ASP.NET Core's own E2E infrastructure.

---

## Routing: YARP Reverse Proxy

**Problem**: Tests need to run multiple app configurations simultaneously — default services, mocked services, different environments — but Playwright can only target one base URL.

**Solution**: A YARP reverse proxy inside the test process routes requests by a custom header.

```mermaid
flowchart TD
    B["Playwright Browser"]

    B -->|"GET /counter<br/>X-Test-Backend: abc123"| YARP

    subgraph test["Test Process"]
        YARP{"YARP Proxy<br/>localhost:dynamic-port"}
    end

    subgraph app1["App (default)"]
        K1["localhost:port-1"]
    end

    subgraph app2["App (FakeWeather)"]
        K2["localhost:port-2"]
    end

    YARP -->|"header = abc123<br/>→ cluster abc123"| K1
    YARP -->|"header = def456<br/>→ cluster def456"| K2

    style test fill:#1a1a2e,stroke:#4a90d9,color:#e0e0e0
    style app1 fill:#1a2e1a,stroke:#5cb85c,color:#e0e0e0
    style app2 fill:#1a2e1a,stroke:#5cb85c,color:#e0e0e0
```

Each `ServerInstance` gets a unique ID. When creating a browser context, `WithServerRouting(server)` sets `ExtraHTTPHeaders["X-Test-Backend"]` to that ID. YARP matches the header and routes to the correct backend cluster.

**Why headers instead of path prefixes?** Playwright injects `ExtraHTTPHeaders` at the CDP level — they propagate to navigations, XHR, fetch, **and WebSocket upgrade requests**. This is critical for Blazor Server, where SignalR establishes a WebSocket connection that must also route to the correct backend.

**Deduplication**: `ServerFixture` computes a key from the app name, override configuration, and environment variables. Identical configurations reuse a running process rather than launching duplicates.

---

## Readiness: Push, Don't Poll

**Problem**: How does the test process know when an app process is ready to accept requests?

Most E2E frameworks poll — TCP probes, health-check loops, or `Thread.Sleep`. Polling is inherently racy: too short and you waste CPU; too long and your tests are slow; either way, you're guessing.

**Solution**: The app process tells you when it's ready.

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

The readiness callback typically fires within 1-3 seconds. A configurable timeout (default: 60s) acts as a safety net, not the primary mechanism.

**Parent process monitoring**: `ParentProcessWatcher` runs as a `BackgroundService` inside the app, polling `Process.HasExited` on the test process PID. If the test process crashes or is killed, the app self-terminates — no orphaned processes.

---

## Service Overrides: Cross-Process DI

**Problem**: `WebApplicationFactory.ConfigureTestServices` lets you swap DI registrations for testing. How do you achieve the same thing across a process boundary?

**Solution**: Environment variables carry the override type and method name. Inside the app, a `DiagnosticListener` observer intercepts host construction — the same mechanism `WebApplicationFactory` uses internally.

```mermaid
sequenceDiagram
    participant Test as Test Code
    participant SI as ServerInstance
    participant App as App Process
    participant DL as DiagnosticListener<br/>"Microsoft.Extensions.Hosting"
    participant HB as IHostBuilder

    Test->>SI: ConfigureServices<TestOverrides>("FakeWeather")
    SI->>App: Launch with E2E_TEST_SERVICES_TYPE<br/>+ E2E_TEST_SERVICES_METHOD

    Note over App: TestReadinessHostingStartup resolves<br/>type + method via reflection

    App->>DL: TestServiceOverrideObserver subscribes
    DL->>HB: "HostBuilding" event fires
    HB->>HB: hostBuilder.ConfigureServices()<br/>→ FakeWeather(services)

    Note over HB: Last-registration-wins:<br/>test registrations override app defaults
```

### Why `DiagnosticListener`?

`WebApplication.CreateBuilder()` emits `"HostBuilding"` and `"HostBuilt"` diagnostic events during host construction. This is the **official extensibility point** for modifying host configuration from outside the app — it's what `WebApplicationFactory` hooks into. The library uses the same mechanism, just from a different process.

### Why reflection?

The test assembly lives in a different process. Environment variables carry the assembly-qualified type name and method name. The startup hook's assembly resolver ensures `Type.GetType()` can find test types. The resolved method receives `IServiceCollection` — standard DI, applied after the app's own registrations.

---

## Async State Control: Deterministic Timing

**Problem**: Blazor streaming rendering (`[StreamRendering]`) sends initial HTML immediately, then patches the DOM when async data arrives. How do you test the loading state **and** the loaded state without race conditions?

**Solution**: Named async gates (`TestLockProvider`) that the test controls explicitly. Data doesn't flow until the test says so.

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

### Why HTTP POST instead of Playwright JavaScript?

During Blazor streaming navigation, the browser is receiving chunked HTML. JavaScript execution via `page.EvaluateAsync()` is blocked. The lock release bypasses the browser entirely — a direct `HttpClient` POST to the app's endpoint completes the `TaskCompletionSource` server-side.

### Race safety

`TestLockProvider.Release(key)` is idempotent: if called before `WaitOn`, it pre-creates a completed TCS. The subsequent `WaitOn` returns immediately. This handles races where the HTTP POST arrives before the service calls `WaitOn`.

### Session isolation

Lock keys use `{sessionId}:{lockName}` format. Each test gets a unique session, so concurrent tests never interfere with each other's locks.

---

## Observability: Fail-Only Artifacts

**Problem**: Tracing and video recording are essential for debugging failures but generate noise on success. Enabling them "only when it fails" requires knowing the outcome before the test ends.

**Solution**: Always trace, conditionally retain. xUnit V3's `TestContext.Current.TestState` tells you the outcome during cleanup.

```mermaid
flowchart TD
    Start["TracingSession.StartAsync()"]
    Start -->|"screenshots + snapshots + sources"| Run["Test Runs"]
    Run --> Dispose["TracingSession.DisposeAsync()"]
    Dispose --> Check{"TestState?"}

    Check -->|"Failed or null"| Save["Save trace.zip + video<br/>Print artifact paths"]
    Check -->|"Passed / Skipped"| Discard["Discard trace<br/>Delete video<br/>Remove empty dir"]

    style Save fill:#8b0000,stroke:#ff4444,color:#ffffff
    style Discard fill:#006400,stroke:#44ff44,color:#ffffff
```

Tracing is always-on with minimal overhead (~60-90KB per trace). Artifacts are retained only on failure and discarded on success.

**`TestState` timing**: xUnit V3 populates `TestContext.Current.TestState` during the `CleaningUp` lifecycle phase (`IAsyncLifetime.DisposeAsync`). If the tracing session is disposed inside the test method body, `TestState` is `null` — the session conservatively saves. For optimal discard-on-pass behavior, use `NewTracedContextAsync` which manages the lifecycle automatically.

**Video recording** is opt-in via `PLAYWRIGHT_RECORD_VIDEO=1`. When enabled, videos are flushed on context close and subject to the same retain/discard logic.

```
test-artifacts/
└── MyTestClass.MyTestMethod/
    ├── trace.zip        # Playwright trace (on failure)
    └── video-*.webm     # Video (when recording enabled + failure)
```

---

## Resource Lock: Prerendering Verification

**Problem**: How do you verify that SSR content rendered correctly *before* Blazor boots and replaces it with interactive components?

**Solution**: Intercept the Blazor framework script in the browser, freezing the page in its prerendered state.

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

The regex pattern `blazor\.web.*\.js` is necessary because .NET 10 fingerprints static assets — `blazor.web.js` becomes `blazor.web.<hash>.js` in published output.
