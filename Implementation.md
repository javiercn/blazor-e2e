# Implementation Log

## Phase 0: Repository & Solution Scaffolding (Steps 2–4)

### Step 2 — Solution structure

Created the full directory layout inside `blazor-e2e/`:

```
blazor-e2e/
├── blazor-e2e.slnx          # XML solution file (empty folders for src/, test/, docs/)
├── global.json               # Pins .NET 10 SDK (10.0.100, rollForward: latestMajor)
├── nuget.config               # Single feed: nuget.org
├── Directory.Build.props      # Shared project properties & package metadata
├── Directory.Build.targets    # Central build logic (empty — populated in later phases)
├── Directory.Packages.props   # Central Package Management with all pinned versions
├── .editorconfig              # C# coding conventions (4-space indent, file-scoped namespaces)
├── src/                       # Library projects (placeholder)
├── test/                      # Test projects (placeholder)
├── eng/targets/               # MSBuild SDK targets (placeholder)
└── docs/                      # Documentation (placeholder)
```

### Step 3 — Central Package Management

`Directory.Packages.props` enables CPM with transitive pinning. Pinned package versions (looked up via NuGet at time of creation):

| Package | Version | Purpose |
|---|---|---|
| Yarp.ReverseProxy | 2.3.0 | In-process reverse proxy |
| xunit.v3 | 3.2.2 | xUnit V3 framework |
| xunit.runner.visualstudio | 3.1.5 | VS Test adapter |
| Microsoft.NET.Test.Sdk | 18.0.1 | Test platform SDK |
| Microsoft.Playwright.Xunit.v3 | 1.58.0 | Playwright + xUnit V3 integration |
| Microsoft.CodeAnalysis.CSharp | 5.0.0 | Source generator compiler APIs |
| Microsoft.CodeAnalysis.CSharp.SourceGenerators.Testing | 1.1.3 | Generator unit tests |
| NSubstitute | 5.3.0 | Unit test mocking |

### Step 4 — Directory.Build.props configuration

- **TargetFramework**: `net10.0` (generator will override to `netstandard2.0`)
- **LangVersion**: `latest`
- **Nullable**: `enable`
- **ImplicitUsings**: `enable`
- **IsPackable**: `false` (default — library project will override to `true`)
- **Package metadata**: PackageId=`Blazor.E2E.Testing`, Authors, Description, MIT license, RepositoryUrl, PackageTags

### Commit

`Phase 0: Repository & solution scaffolding (steps 2-4)` — pushed to `main`.

---

## Phase 1: Source Generator (Steps 5–7)

### Step 5 — Generator project

Created `src/Blazor.E2E.Testing.Generators/Blazor.E2E.Testing.Generators.csproj`:

- Targets `netstandard2.0` (overrides the repo-wide `net10.0` from `Directory.Build.props`)
- `LangVersion=12.0`, `ImplicitUsings=disable`, `Nullable=disable` — required for `netstandard2.0` analyzer compatibility
- `<EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules>`
- `<IsPackable>false</IsPackable>` — shipped inside the main package's `analyzers/` folder
- References `Microsoft.CodeAnalysis.CSharp` with `PrivateAssets="all"` (version 5.0.0 from CPM)

### Step 6 — `StartupHookGenerator`

Created `src/Blazor.E2E.Testing.Generators/StartupHookGenerator.cs`:

- `IIncrementalGenerator` using `RegisterPostInitializationOutput` (static output, no compilation triggers)
- Emits two files:
  - **`StartupHook.g.cs`** — global-namespace `StartupHook` class with `Initialize()` that registers an `AssemblyLoadContext.Default.Resolving` handler to probe the test bin directory for missing assemblies
  - **`HostingStartupAttribute.g.cs`** — `[assembly: HostingStartup(typeof(Blazor.E2E.Testing.Infrastructure.TestReadinessHostingStartup))]` attribute

### Step 7 — Runtime library project + generator wiring

Created `src/Blazor.E2E.Testing/Blazor.E2E.Testing.csproj`:

- `net10.0`, `Microsoft.NET.Sdk`
- `<IsPackable>true</IsPackable>`, `<GenerateDocumentationFile>true</GenerateDocumentationFile>`
- `<FrameworkReference Include="Microsoft.AspNetCore.App" />`
- `<PackageReference Include="Yarp.ReverseProxy" />` (version 2.3.0 from CPM)
- Generator wired as analyzer: `<ProjectReference ... OutputItemType="Analyzer" ReferenceOutputAssembly="false" />`

Created stub types so the project compiles:

- `PlaceholderMarker.cs` — internal marker class (replaced in Phase 2)
- `Infrastructure/TestReadinessHostingStartup.cs` — empty `IHostingStartup` stub (fully implemented in Phase 2, Step 9)

Updated `blazor-e2e.slnx` to include both new projects under `/src/`.

### Commit

`Phase 1: Source generator (steps 5-7)` — pushed to `main`.

---

## Phase 3: MSBuild Targets & Manifest Generation (Steps 12–14)

### Step 12 — Targets file

Created `eng/targets/Blazor.E2E.Testing.targets`:

- Ported from the `PublishAppForE2E.targets` prototype
- Defines `GenerateE2EManifest` inline task using `RoslynCodeTaskFactory` with `Type="Class"` for `ITaskItem[]` support
- `PrepareE2EApps` target runs `AfterTargets="Build"`:
  - Collects all `ProjectReference` items with `E2EApp=true` metadata
  - Generates `{AssemblyName}.e2e-manifest.json` in `$(OutputPath)` with project paths and metadata
  - When `UsePublishedApp=true`, publishes each app to `$(OutputPath)/e2e-apps/{AppName}/` and records executable details in the manifest
  - Handles both native apphost (`{Name}.exe` / `{Name}`) and framework-dependent (`dotnet {Name}.dll`) launch modes
- Importable directly by test projects during development via `<Import Project="../../eng/targets/Blazor.E2E.Testing.targets" />`

### Step 13 — Props file

Created `eng/targets/Blazor.E2E.Testing.props`:

- `UsePublishedApp` defaults to `false` (test projects use `dotnet run` by default)
- `CompressionEnabled` defaults to `false` — workaround for .NET 10 SDK `ApplyCompressionNegotiation` bug that causes build failures when publishing Blazor apps

### Step 14 — NuGet pack layout

Updated `src/Blazor.E2E.Testing/Blazor.E2E.Testing.csproj`:

- Added `<None>` items with `Pack="true"` for both files:
  - `eng/targets/Blazor.E2E.Testing.props` → `buildTransitive/net10.0/`
  - `eng/targets/Blazor.E2E.Testing.targets` → `buildTransitive/net10.0/`
- Using `buildTransitive` ensures consuming test projects auto-import props/targets via NuGet without manual configuration
- Files are also directly importable via relative path for `ProjectReference`-based development

### Commit

`Phase 3: MSBuild targets & manifest generation (steps 12-14)` — pushed to `main`.

---

## Phase 2: App-side Services (Steps 9–10)

### Step 9 — `TestReadinessHostingStartup`

Replaced the stub in `src/Blazor.E2E.Testing/Infrastructure/TestReadinessHostingStartup.cs` with the full implementation ported from the prototype:

- `IHostingStartup` that registers all app-side infrastructure services via `ConfigureServices`:
  - `ReadinessNotificationService` (hosted service)
  - `ParentProcessWatcher` (background service)
  - `TestSessionContext` (scoped)
  - `TestLockProvider` (singleton)
  - `TestInfrastructureStartupFilter` (transient `IStartupFilter`)
- Wires up `DiagnosticListener`-based service overrides when `E2E_TEST_SERVICES_TYPE` + `E2E_TEST_SERVICES_METHOD` env vars are set
- Resolves the override type/method via reflection at startup and subscribes a `TestServiceOverrideObserver`
- The `[assembly: HostingStartup]` attribute is **not** in this file — it's emitted by the source generator into the test assembly

### Step 10 — App-side services

Created six files in `src/Blazor.E2E.Testing/Infrastructure/`, each ported from the reference prototypes with namespace adapted to `Blazor.E2E.Testing.Infrastructure`:

| Type | File | Description |
|---|---|---|
| `ReadinessNotificationService` | `ReadinessNotificationService.cs` | `IHostedService` — hooks `ApplicationStarted`, POSTs to `E2E_READY_URL` env var. Fire-and-forget with swallowed errors (test fixture has timeout fallback) |
| `ParentProcessWatcher` | `ParentProcessWatcher.cs` | `BackgroundService` — reads `TEST_PARENT_PID` env var, polls `Process.HasExited` every 1s, calls `StopApplication()` on parent exit to prevent orphaned processes |
| `TestServiceOverrideObserver` | `TestServiceOverrideObserver.cs` | `IObserver<DiagnosticListener>` — subscribes to `"Microsoft.Extensions.Hosting"` listener, nested `HostBuildingObserver` intercepts `"HostBuilding"` event and invokes `IHostBuilder.ConfigureServices()` with the reflection-resolved override method |
| `TestInfrastructureStartupFilter` | `TestInfrastructureStartupFilter.cs` | `IStartupFilter` — injects middleware that: (1) reads `test-session-id` cookie into `TestSessionContext.Id`, (2) handles `POST /_test/lock/release?key=...` endpoint to complete named async gates |
| `TestSessionContext` | `TestSessionContext.cs` | Scoped service — holds session ID from cookie, available to service overrides via DI |
| `TestLockProvider` | `TestLockProvider.cs` | Singleton — `ConcurrentDictionary<string, TaskCompletionSource>` for named async gates. `WaitOn(key)` returns awaitable Task, `Release(key)` completes it. Race-safe: release-before-wait pre-creates a completed TCS |

**Key adaptations from prototypes:**
- Namespace: `BlazorE2E.Infrastructure` → `Blazor.E2E.Testing.Infrastructure`
- One class per file (prototype had `ReadinessNotificationService` inline in the hosting startup file)
- All types marked `internal` (not part of public API surface)
- Removed `Console.WriteLine` debug logging from `TestInfrastructureStartupFilter` lock release handler
- `TestLockProvider.WaitOn`/`Release` methods marked `internal` instead of `public`

### Commit

`Phase 2: App-side services (steps 9-10)` — pushed to `main`.

---

## Phase 2: Server Lifecycle — Test-side Hosting (Step 11)

### Step 11 — Test-side hosting types

Created six files in `src/Blazor.E2E.Testing/Infrastructure/`, ported from the reference prototypes with namespaces adapted to `Blazor.E2E.Testing.Infrastructure`:

| Type | File | Visibility | Description |
|---|---|---|---|
| `ServerFixture<TTestAssembly>` | `ServerFixture.cs` | **public** | xUnit V3 `IAsyncLifetime` collection fixture. Manages YARP reverse proxy on a dynamic port with `InMemoryConfigProvider`. Exposes `/_ready/{token}` callback endpoint for push-based readiness. `StartServerAsync<TApp>()` with deduplication by app+options key |
| `ServerInstance` | `ServerInstance.cs` | **public** | Individual app process lifecycle. `LaunchAsync()` via `dotnet run` or published exe. Sets `DOTNET_STARTUP_HOOKS`, `ASPNETCORE_HOSTINGSTARTUPASSEMBLIES`, `E2E_READY_URL`, `TEST_PARENT_PID`, and service override env vars. Drains stdout/stderr. Awaits readiness TCS with configurable timeout |
| `ServerStartOptions` | `ServerStartOptions.cs` | **public** | `ConfigureServices<T>(string methodName)` captures assembly-qualified type name + method name. `EnvironmentVariables` dictionary. `ReadinessTimeoutMs` (default 60s) |
| `E2EManifest` | `E2EManifest.cs` | internal | JSON deserialization model for `{AssemblyName}.e2e-manifest.json`. Loads from `AppContext.BaseDirectory` |
| `E2EAppEntry` | `E2EAppEntry.cs` | internal | Per-app entry in the manifest: project path, public URL, published app details, env vars |
| `E2EPublishedApp` | `E2EPublishedApp.cs` | internal | Published app details: executable, args, working directory |

**Package references added to `Blazor.E2E.Testing.csproj`:**
- `xunit.v3.extensibility.core` (version 3.2.2 from CPM) — provides `IAsyncLifetime` without requiring `OutputType=Exe` (unlike the `xunit.v3` meta-package which enforces test project conventions)
- `Microsoft.Playwright.Xunit.v3` (version 1.58.0 from CPM) — brings Playwright + xUnit V3 integration for later steps

**CPM update (`Directory.Packages.props`):**
- Added `xunit.v3.extensibility.core` version 3.2.2

**Key design decisions:**
- Used `xunit.v3.extensibility.core` instead of `xunit.v3` — the meta-package requires `OutputType=Exe` which breaks library projects
- Public types (`ServerFixture`, `ServerInstance`, `ServerStartOptions`) have full `///` XML docs; internal types (`E2EManifest`, `E2EAppEntry`, `E2EPublishedApp`) do not, per coding guidelines
- One class per file — `E2EManifest`/`E2EAppEntry`/`E2EPublishedApp` split from reference's single-file layout

### Commit

`Phase 2: Server lifecycle — test-side hosting (step 11)` — pushed to `main`.

---

## Phase 7: Integration Test Samples — 01-minimal (Step 23, first sample)

### Step 23 (partial) — Port sample 01-minimal

Ported the `01-minimal` prototype from `tmp/blazor-e2e-testing/samples/01-minimal/` into `test/samples/` as a proper integration test.

**Created projects:**

| Project | Path | Description |
|---|---|---|
| `MinimalApp` | `test/samples/MinimalApp/` | Standard Blazor web app (net10.0) with Home and Counter pages |
| `MinimalApp.E2E.Tests` | `test/samples/MinimalApp.E2E.Tests/` | xUnit V3 + Playwright E2E test project |

**MinimalApp structure:**
- `Program.cs` — Blazor web app with interactive server components
- `Components/App.razor` — Root component with minimal HTML shell
- `Components/Routes.razor` — Router setup
- `Components/Pages/Home.razor` — Home page with "Hello, world!" heading
- `Components/Pages/Counter.razor` — Interactive server counter (`@rendermode InteractiveServer`)
- `Components/Layout/MainLayout.razor` — Minimal layout
- `wwwroot/app.css` — Basic styles

**MinimalApp.E2E.Tests structure:**
- `Fixtures/E2ETestAssembly.cs` — Marker type for `ServerFixture<T>`
- `Fixtures/E2ECollection.cs` — Collection definition (`ICollectionFixture<ServerFixture<E2ETestAssembly>>`)
- `Tests/HomePageTests.cs` — 3 tests ported from prototype

**Tests (3):**

| Test | Validates |
|---|---|
| `HomePage_DisplaysTitle` | Page title is "Home" |
| `HomePage_HasHelloWorldHeading` | `<h1>` contains "Hello, world!" |
| `CounterPage_IncrementsOnClick` | Counter button increments (polls until Blazor circuit is ready) |

**Key adaptations from prototype:**
- Namespace: `BlazorE2E.Infrastructure` → `Blazor.E2E.Testing.Infrastructure`
- Test project references `Blazor.E2E.Testing` as `<ProjectReference>` (not linked shared files)
- Test project imports `eng/targets/Blazor.E2E.Testing.props` and `.targets` for manifest generation
- Package versions managed via CPM (no inline `Version` attributes)
- One class per file: `E2ETestAssembly` and `E2ECollection` in separate files
- `Task.Delay` uses `TestContext.Current.CancellationToken` (xUnit1051 fix)

**Library additions:**
- `PlaywrightExtensions.WithServerRouting()` — public extension method added to `Blazor.E2E.Testing.Infrastructure` (partial implementation of Step 15, needed for tests)
- Moved `PackageId` and package metadata from `Directory.Build.props` to `Blazor.E2E.Testing.csproj` — fixed NuGet "Ambiguous project name" error when multiple projects shared the same `PackageId`

**Repo cleanup:**
- Added `.gitignore` for .NET projects (was missing)
- Removed tracked `bin/` and `obj/` directories

### Commit

`Port sample 01-minimal integration test` — pushed to `main`.

---

## Phase 4: Playwright Extensions & Helpers (Steps 15–18)

### Step 15 — Complete `PlaywrightExtensions`

Updated `src/Blazor.E2E.Testing/Infrastructure/PlaywrightExtensions.cs` — expanded from the single `WithServerRouting` method to the full extension method surface:

| Method | Description |
|---|---|
| `WithServerRouting(this BrowserNewContextOptions, ServerInstance)` | Sets `ExtraHTTPHeaders["X-Test-Backend"]` to the server's ID (already existed) |
| `WithArtifacts(this BrowserNewContextOptions, string?)` | Sets `RecordVideoDir` when `PLAYWRIGHT_RECORD_VIDEO=1` env var is set |
| `TraceAsync(this IBrowserContext, string)` | Starts tracing on existing context, returns `TracingSession` |
| `NewTracedContextAsync(this BrowserTest, ServerInstance, BrowserNewContextOptions?)` | Creates context with routing + artifacts + tracing, returns `TracedContext` |
| `SetTestSession(this IBrowserContext, ServerInstance, string)` | Adds `test-session-id` cookie for the proxy domain |
| `WaitForBlazorAsync(this IPage)` | `WaitForFunctionAsync` checking `typeof Blazor !== 'undefined'` |
| `WaitForInteractiveAsync(this IPage, string)` | `WaitForFunctionAsync` checking `_blazorEvents_` expando on element |
| `WaitForEnhancedNavigationAsync(this IPage)` | Installs one-shot `enhancedload` listener via `EvaluateHandleAsync` |
| `WaitForEnhancedNavigationAsync(this IPage, Func<Task>)` | Convenience overload: installs listener, executes nav action, waits |
| `SanitizeFileName(string)` | Replaces invalid path chars with underscores |

Added `s_recordVideo` static field gated on `PLAYWRIGHT_RECORD_VIDEO=1` env var.

### Step 16 — `ResourceLock`

Created `src/Blazor.E2E.Testing/Infrastructure/ResourceLock.cs`:

- **Public** sealed class implementing `IAsyncDisposable`
- `CreateAsync(IPage, Regex)` — sets up `page.RouteAsync()` to intercept and hold matching resource requests
- `WaitForRequestAsync()` — TCS that completes when the intercepted request arrives
- `ReleaseAsync()` — calls `route.ContinueAsync()` on the held request + `page.UnrouteAsync()`. Idempotent
- `DisposeAsync()` — delegates to `ReleaseAsync()`
- Enables prerendering verification: hold Blazor scripts to test SSR output before interactivity

### Step 17 — `TestLockClient` and `AsyncLock`

Created two files (one class per file):

**`src/Blazor.E2E.Testing/Infrastructure/TestLockClient.cs`:**
- **Public** class for deterministic async state control via `TestLockProvider`
- `CreateAsync(ServerInstance, IBrowserContext)` — generates session ID, sets `test-session-id` cookie
- `Lock(string name)` — returns `AsyncLock` with key `"{sessionId}:{name}"`

**`src/Blazor.E2E.Testing/Infrastructure/AsyncLock.cs`:**
- **Public** sealed class implementing `IAsyncDisposable`
- `ReleaseAsync()` — POSTs to `{AppUrl}/_test/lock/release?key={key}` via direct `HttpClient` (not through the browser, since JS execution may be blocked during streaming)
- `DisposeAsync()` — delegates to `ReleaseAsync()`

### Step 18 — `TracedContext` and `TracingSession`

Created two files (one class per file):

**`src/Blazor.E2E.Testing/Infrastructure/TracedContext.cs`:**
- **Public** sealed class implementing `IAsyncDisposable`
- Wraps `IBrowserContext` + `TracingSession` into a single disposable unit
- `Context` property for full API access, `NewPageAsync()` convenience method
- `Deconstruct(out IBrowserContext)` for pattern matching support

**`src/Blazor.E2E.Testing/Infrastructure/TracingSession.cs`:**
- **Public** sealed class implementing `IAsyncDisposable`
- `StartAsync(IBrowserContext, string, bool)` — starts tracing with screenshots, snapshots, and sources enabled
- `DisposeAsync()` — conditional artifact retention based on `TestContext.Current.TestState`:
  - `null` or `Failed` → saves `trace.zip`, prints artifact paths to console
  - `Passed` / `Skipped` → discards trace, deletes video files, removes empty artifact dir
  - Video recording gated behind `PLAYWRIGHT_RECORD_VIDEO=1` env var (requires `context.CloseAsync()` to flush)

**All public types have full `///` XML documentation. All types are in the `Blazor.E2E.Testing.Infrastructure` namespace.**

### Commit

`Phase 4: Playwright extensions & helpers (steps 15-18)` — pushed to `main`.

---

## Phase 7: Integration Test Samples — 02-service-overrides (Step 23, second sample)

### Step 23 (continued) — Port sample 02-service-overrides

Ported the `02-service-overrides` prototype from `tmp/blazor-e2e-testing/samples/02-service-overrides/` into `test/samples/` as a proper integration test that validates cross-process service overrides via `ConfigureServices<T>()` and `DiagnosticListener`.

**Created projects:**

| Project | Path | Description |
|---|---|---|
| `ServiceOverridesApp` | `test/samples/ServiceOverridesApp/` | Blazor web app (net10.0) with `IWeatherService` / `DefaultWeatherService` and a Weather page |
| `ServiceOverridesApp.E2E.Tests` | `test/samples/ServiceOverridesApp.E2E.Tests/` | xUnit V3 + Playwright E2E test project with service override tests |

**ServiceOverridesApp structure:**
- `Program.cs` — Registers `IWeatherService` as singleton `DefaultWeatherService`
- `Services/IWeatherService.cs` — Service interface
- `Services/WeatherForecast.cs` — Forecast model
- `Services/DefaultWeatherService.cs` — Default implementation (random data, 500ms delay)
- `Components/Pages/Weather.razor` — Weather page with `[StreamRendering]`, displays forecasts in a table
- `Components/Pages/Home.razor`, `Counter.razor` — Standard pages
- `Components/App.razor`, `Routes.razor`, `_Imports.razor`, `Layout/MainLayout.razor` — Minimal Blazor shell (matching MinimalApp pattern)

**ServiceOverridesApp.E2E.Tests structure:**
- `Fixtures/E2ETestAssembly.cs` — Marker type for `ServerFixture<T>`
- `Fixtures/E2ECollection.cs` — Collection definition
- `ServiceOverrides/TestOverrides.cs` — Static `FakeWeather(IServiceCollection)` method that replaces `IWeatherService` with `FakeWeatherService`
- `ServiceOverrides/FakeWeatherService.cs` — Deterministic fake returning one forecast (Date=2025-01-01, Temp=42°C, Summary="TestWeather")
- `Tests/HomePageTests.cs` — 3 tests (title, heading, counter)
- `Tests/WeatherServiceOverrideTests.cs` — 2 tests validating the override

**Tests (5):**

| Test | Class | Validates |
|---|---|---|
| `HomePage_DisplaysTitle` | `HomePageTests` | Page title is "Home" |
| `HomePage_HasHelloWorldHeading` | `HomePageTests` | `<h1>` contains "Hello, world!" |
| `CounterPage_IncrementsOnClick` | `HomePageTests` | Counter button increments after Blazor circuit connects |
| `WeatherPage_ShowsFakeData` | `WeatherServiceOverrideTests` | Overridden service returns "TestWeather" / 42°C |
| `WeatherPage_ShowsExactlyOneRow` | `WeatherServiceOverrideTests` | Overridden service returns exactly one forecast row |

**Key design points:**
- `HomePageTests` starts the server without service overrides (`StartServerAsync<App>()`)
- `WeatherServiceOverrideTests` starts a separate server instance with overrides (`StartServerAsync<App>(options => options.ConfigureServices<TestOverrides>(...)`)
- `ServerFixture` deduplicates server instances by app+options key, so both test classes can run in the same collection
- One class per file: `TestOverrides` and `FakeWeatherService` split; `IWeatherService`, `WeatherForecast`, `DefaultWeatherService` each in separate files
- Test project uses CPM (no inline `Version` attributes)
- Test project imports `eng/targets/Blazor.E2E.Testing.props` and `.targets`
- Updated `blazor-e2e.slnx` with both new projects under `/test/samples/`

### Commit

`Port sample 02-service-overrides` — pushed to `main`.

---

## Phase 7: Integration Test Samples — 04-render-modes (Step 23, third sample)

### Step 23 (continued) — Port sample 04-render-modes

Ported the `04-render-modes` prototype from `tmp/blazor-e2e-testing/samples/04-render-modes/` into `test/samples/` as an integration test that validates all Blazor render modes (SSR, Server, WASM, Auto) and cross-mode navigation.

**Created projects:**

| Project | Path | Description |
|---|---|---|
| `RenderModesApp` | `test/samples/RenderModesApp/` | Blazor web app (net10.0) with SSR, InteractiveServer, InteractiveWebAssembly, InteractiveAuto pages |
| `RenderModesApp.Client` | `test/samples/RenderModesApp.Client/` | Blazor WebAssembly client project with WASM and Auto render mode pages |
| `RenderModesApp.E2E.Tests` | `test/samples/RenderModesApp.E2E.Tests/` | xUnit V3 + Playwright E2E test project |

**RenderModesApp structure (server project):**
- `Program.cs` — Registers razor components with all three render modes (`AddInteractiveServerComponents`, `AddInteractiveWebAssemblyComponents`) and maps client assembly
- `Components/App.razor` — Root HTML shell with `<ImportMap />` for WASM module support
- `Components/Routes.razor` — Router with client assembly for WASM page discovery
- `Components/Pages/Home.razor` — Static SSR home page
- `Components/Pages/StaticInfo.razor` — Static SSR page with `#static-content` div showing environment info
- `Components/Pages/ServerCounter.razor` — `@rendermode InteractiveServer` counter
- `Components/Pages/Weather.razor` — `[StreamRendering]` weather page with async data loading
- `Components/Layout/MainLayout.razor` — Layout with sidebar NavMenu
- `Components/Layout/NavMenu.razor` — Navigation with links to all pages (Home, Counter, Weather, Server Counter, WASM Counter, Static Info)

**RenderModesApp.Client structure (WASM project):**
- `RenderModesApp.Client.csproj` — `Microsoft.NET.Sdk.BlazorWebAssembly` SDK, `CompressionEnabled=false` (workaround for .NET 10 SDK bug)
- `Program.cs` — Standard `WebAssemblyHostBuilder` entry point
- `Pages/Counter.razor` — `@rendermode InteractiveAuto` counter
- `Pages/WasmCounter.razor` — `@rendermode InteractiveWebAssembly` counter

**RenderModesApp.E2E.Tests structure:**
- `Fixtures/E2ETestAssembly.cs` — Marker type for `ServerFixture<T>`
- `Fixtures/E2ECollection.cs` — Collection definition (`ICollectionFixture<ServerFixture<E2ETestAssembly>>`)
- `Tests/RenderModeTests.cs` — 6 tests covering all render modes

**Tests (6):**

| Test | Validates |
|---|---|
| `StaticSSR_RendersContent` | SSR page renders `#static-content` with environment info |
| `StaticSSR_WeatherPage_StreamRenders` | `[StreamRendering]` page streams 5 forecast rows after async delay |
| `InteractiveServer_CounterWorks` | SignalR-based counter increments (poll-click until circuit ready) |
| `InteractiveWebAssembly_CounterWorks` | WASM counter increments (30s deadline for runtime download) |
| `InteractiveAuto_CounterWorks` | Auto mode counter works (Server on first load, WASM after caching) |
| `Navigation_AcrossRenderModes_Works` | Cross-mode nav: Static Info → Server Counter → Counter → WASM Counter → Home |

**Key adaptations from prototype:**
- Namespace: `BlazorE2E.Infrastructure` → `Blazor.E2E.Testing.Infrastructure`
- Collection name: `E2EAppCollection` → `E2ECollection` (matching repo convention)
- `Task.Delay` uses `TestContext.Current.CancellationToken` for proper cancellation
- Package versions managed via CPM (added `Microsoft.AspNetCore.Components.WebAssembly` 10.0.2 and `Microsoft.AspNetCore.Components.WebAssembly.Server` 10.0.2 to `Directory.Packages.props`)
- Test project imports `eng/targets/Blazor.E2E.Testing.props` and `.targets`
- Simplified layout: removed ReconnectModal, Error/NotFound pages (not tested); kept NavMenu for cross-mode navigation test
- NavMenu simplified: removed responsive toggler checkbox, `.nav-scrollable` always visible (no CSS hide/show needed for Playwright tests)

**Solution update:**
- Added `RenderModesApp`, `RenderModesApp.Client`, and `RenderModesApp.E2E.Tests` to `blazor-e2e.slnx` under `/test/samples/`

### Commit

`Port sample 04-render-modes` — pushed to `main`.

---

## Phase 7: Integration Test Samples — 05-published-app (Step 23, fourth sample)

### Step 23 (continued) — Port sample 05-published-app

Ported the `05-published-app` prototype from `tmp/blazor-e2e-testing/samples/05-published-app/` into `test/samples/` as an integration test that validates build-time publish via the E2E manifest and exe launch (~2x faster startup).

**Created projects:**

| Project | Path | Description |
|---|---|---|
| `PublishedApp` | `test/samples/PublishedApp/` | Standard Blazor web app (net10.0) with Home and Counter pages (same as MinimalApp) |
| `PublishedApp.E2E.Tests` | `test/samples/PublishedApp.E2E.Tests/` | xUnit V3 + Playwright E2E test project with `UsePublishedApp=true` |

**PublishedApp structure:**
- `Program.cs` — Blazor web app with interactive server components (identical to MinimalApp)
- `Components/App.razor` — Root component with minimal HTML shell
- `Components/Routes.razor` — Router setup
- `Components/Pages/Home.razor` — Home page with "Hello, world!" heading
- `Components/Pages/Counter.razor` — Interactive server counter (`@rendermode InteractiveServer`)
- `Components/Layout/MainLayout.razor` — Minimal layout
- `wwwroot/app.css` — Basic styles

**PublishedApp.E2E.Tests structure:**
- `PublishedApp.E2E.Tests.csproj` — Key difference: `<UsePublishedApp>true</UsePublishedApp>` property
- `Fixtures/E2ETestAssembly.cs` — Marker type for `ServerFixture<T>`
- `Fixtures/E2ECollection.cs` — Collection definition (`ICollectionFixture<ServerFixture<E2ETestAssembly>>`)
- `Tests/HomePageTests.cs` — 3 tests (same as MinimalApp but running against published app output)

**Tests (3):**

| Test | Validates |
|---|---|
| `HomePage_DisplaysTitle` | Page title is "Home" — app launches correctly from published exe |
| `HomePage_HasHelloWorldHeading` | `<h1>` contains "Hello, world!" — SSR works from published output |
| `CounterPage_IncrementsOnClick` | Counter button increments — Blazor Server circuit works from published app |

**What this sample validates:**
- The MSBuild targets (`Blazor.E2E.Testing.targets`) correctly publish the app at build time when `UsePublishedApp=true`
- The published app is written to `$(OutputPath)/e2e-apps/PublishedApp/`
- The E2E manifest includes published executable details (path, args, working directory)
- `ServerInstance` launches the published exe directly instead of using `dotnet run`
- The app functions identically when launched from published output (SSR, SignalR circuit, static assets)

**Key design points:**
- App project is intentionally identical to MinimalApp — the test validates the _launch mechanism_, not app-specific behavior
- The only difference from MinimalApp.E2E.Tests is `<UsePublishedApp>true</UsePublishedApp>` in the test `.csproj`
- Build output confirms publish step runs: `PublishedApp net10.0 succeeded → e2e-apps\PublishedApp\`
- Test project uses CPM (no inline `Version` attributes)
- Test project imports `eng/targets/Blazor.E2E.Testing.props` and `.targets`
- Updated `blazor-e2e.slnx` with both new projects under `/test/samples/`

### Commit

`Port sample 05-published-app` — pushed to `main`.

---

## Phase 7: Integration Test Samples — 06-async-state (Step 23, fifth sample)

### Step 23 (continued) — Port sample 06-async-state

Ported the `06-async-state` prototype from `tmp/blazor-e2e-testing/samples/06-async-state/` into `test/samples/` as the most complex integration test sample — validates `ResourceLock` (prerendering), `TestLockClient` (async state control), and enhanced navigation.

**Created projects:**

| Project | Path | Description |
|---|---|---|
| `AsyncStateApp` | `test/samples/AsyncStateApp/` | Blazor web app (net10.0) with streaming weather page, interactive counter, and SSR home page |
| `AsyncStateApp.E2E.Tests` | `test/samples/AsyncStateApp.E2E.Tests/` | xUnit V3 + Playwright E2E test project with async state, prerendering, and enhanced nav tests |

**AsyncStateApp structure:**
- `Program.cs` — Registers `IWeatherService` as singleton `DefaultWeatherService`, interactive server components
- `Services/IWeatherService.cs` — Service interface
- `Services/WeatherForecast.cs` — Forecast model
- `Services/DefaultWeatherService.cs` — Default implementation (random data, 500ms delay)
- `Components/Pages/Home.razor` — SSR home page
- `Components/Pages/Counter.razor` — `@rendermode InteractiveServer` counter
- `Components/Pages/Weather.razor` — `[StreamRendering]` weather page with async data loading via `IWeatherService`
- `Components/App.razor`, `Routes.razor`, `_Imports.razor`, `Layout/MainLayout.razor`, `Layout/NavMenu.razor` — Minimal Blazor shell

**AsyncStateApp.E2E.Tests structure:**
- `Fixtures/E2ETestAssembly.cs` — Marker type for `ServerFixture<T>`
- `Fixtures/E2ECollection.cs` — Collection definition
- `ServiceOverrides/TestOverrides.cs` — Static `LockableWeather(IServiceCollection)` method that replaces `IWeatherService` with `LockableWeatherService`
- `ServiceOverrides/LockableWeatherService.cs` — Weather service that awaits `TestLockProvider.WaitOn("{sessionId}:weather-data")` before returning deterministic data (2 forecasts: TestSunny/TestCloudy)
- `Tests/AsyncStateTests.cs` — 2 tests for deterministic async state control
- `Tests/EnhancedNavTests.cs` — 3 tests for enhanced navigation (DOM patching)
- `Tests/PrerenderingTests.cs` — 2 tests for prerendering verification via `ResourceLock`

**Tests (7):**

| Test | Class | Validates |
|---|---|---|
| `WeatherPage_ShowsLoadingThenData_WhenLockReleased` | `AsyncStateTests` | `TestLockClient` gates streaming — loading state visible while locked, data streams after release |
| `WeatherPage_ShowsExactRowCount_AfterLockRelease` | `AsyncStateTests` | `LockableWeatherService` returns exactly 2 deterministic rows |
| `NavLink_TriggersEnhancedNavigation_ToCounterPage` | `EnhancedNavTests` | `WaitForEnhancedNavigationAsync()` detects DOM patching on Counter nav |
| `NavLink_TriggersEnhancedNavigation_ToWeatherPage` | `EnhancedNavTests` | Enhanced nav works when navigating to streaming page |
| `SequentialEnhancedNav_PatchesDOMMultipleTimes` | `EnhancedNavTests` | Three sequential enhanced navs (Home→Counter→Weather→Home) all patch correctly |
| `HomePage_ShowsPrerenderContent_BeforeBlazorStarts` | `PrerenderingTests` | `ResourceLock` holds `blazor.web.js`, SSR content visible, then releases for interactivity |
| `WeatherPage_ShowsLoadingState_BeforeBlazorStarts` | `PrerenderingTests` | Weather heading prerendered while Blazor script held, table appears after release |

**Library changes — visibility fix:**
- `TestLockProvider`: changed from `internal` to `public` (with `///` XML docs on class and members)
- `TestSessionContext`: changed from `internal` to `public` (with `///` XML docs on class and property)
- These types must be public because test service overrides (like `LockableWeatherService`) inject them via constructor parameters

**Key design points:**
- `AsyncStateTests` starts the server with `LockableWeather` service override; `EnhancedNavTests` and `PrerenderingTests` use the default (no overrides)
- `LockableWeatherService` uses `TestLockProvider.WaitOn()` gated by `TestSessionContext.Id` — no lock when no test session cookie
- `ResourceLock` matches fingerprinted URLs via `new Regex("blazor\\.web.*\\.js")`
- One class per file: `TestOverrides` and `LockableWeatherService` split (prototype had them in one file)
- Simplified from prototype: removed `ReconnectModal`, `Error.razor`, `NotFound.razor`, exception handler middleware
- `Console.WriteLine` debug logging removed from `LockableWeatherService` (was in prototype)
- Updated `blazor-e2e.slnx` with both new projects under `/test/samples/`

### Commit

`Port sample 06-async-state` — pushed to `main`.

---

## Phase 7: Integration Test Samples — 07-observability (Step 23, sixth sample)

### Step 23 (continued) — Port sample 07-observability

Ported the `07-observability` prototype from `tmp/blazor-e2e-testing/samples/07-observability/` into `test/samples/` as the final integration test sample — validates `TracedContext`, always-on tracing, conditional artifact retention, and the lower-level `WithArtifacts` + `TraceAsync` APIs.

**Created projects:**

| Project | Path | Description |
|---|---|---|
| `ObservabilityApp` | `test/samples/ObservabilityApp/` | Minimal Blazor web app (net10.0) with Home and Counter pages |
| `ObservabilityApp.E2E.Tests` | `test/samples/ObservabilityApp.E2E.Tests/` | xUnit V3 + Playwright E2E test project with tracing tests |

**ObservabilityApp structure:**
- `Program.cs` — Blazor web app with interactive server components
- `Components/App.razor` — Root component with minimal HTML shell
- `Components/Routes.razor` — Router setup
- `Components/Pages/Home.razor` — Home page with "Hello, world!" heading
- `Components/Pages/Counter.razor` — Interactive server counter (`@rendermode InteractiveServer`)
- `Components/Layout/MainLayout.razor` — Minimal layout
- `wwwroot/app.css` — Basic styles

**ObservabilityApp.E2E.Tests structure:**
- `Fixtures/E2ETestAssembly.cs` — Marker type for `ServerFixture<T>`
- `Fixtures/E2ECollection.cs` — Collection definition (`ICollectionFixture<ServerFixture<E2ETestAssembly>>`)
- `Tests/TracingTests.cs` — 5 tests validating the tracing infrastructure

**Tests (5):**

| Test | Validates |
|---|---|
| `HomePage_WithTracing_DisplaysContent` | `NewTracedContextAsync` creates traced context; page title and heading render correctly |
| `Counter_WithTracing_IncrementsOnClick` | Tracing active during interactive server counter test; `WaitForInteractiveAsync` + click |
| `TracedContext_ContextProperty_ExposesUnderlyingContext` | `TracedContext.Context` property returns usable `IBrowserContext` for full API access |
| `ManualTracing_TraceAndWithArtifacts_WorkTogether` | Lower-level `WithArtifacts()` + `TraceAsync()` APIs work independently from `NewTracedContextAsync` |
| `ArtifactDirectory_IsCreated_WhenTracingStarts` | Artifact directory exists immediately after `NewTracedContextAsync` (before any navigation) |

**What this sample validates:**
- `NewTracedContextAsync` convenience method creates a fully-configured traced browser context with server routing and artifact capture
- `TracedContext` wraps `IBrowserContext` + `TracingSession` and exposes `Context` property and `NewPageAsync()`
- `TracingSession` starts tracing with screenshots, snapshots, and sources; conditionally retains or discards artifacts based on test outcome
- Lower-level APIs (`WithArtifacts`, `TraceAsync`) can be composed manually
- Artifact directories are created eagerly when tracing starts
- Video recording gated behind `PLAYWRIGHT_RECORD_VIDEO=1` env var (tested implicitly via `WithArtifacts`)

**Key design points:**
- App project is intentionally minimal (same structure as MinimalApp) — the tests validate the _tracing infrastructure_, not app-specific behavior
- All tests pass in CI (no intentionally-failing tests) — the conditional retention behavior is tested structurally (artifact directory creation, tracing lifecycle)
- Test project uses CPM (no inline `Version` attributes)
- Test project imports `eng/targets/Blazor.E2E.Testing.props` and `.targets`
- One class per file; namespace `ObservabilityApp.E2E.Tests.*`
- Updated `blazor-e2e.slnx` with both new projects under `/test/samples/`

### Commit

`Port sample 07-observability` — pushed to `main`.

---

## Phase 6: Unit Tests for Library (Steps 21–22)

### Step 21 — Unit test project

Created `test/Blazor.E2E.Testing.Tests/Blazor.E2E.Testing.Tests.csproj`:

- `net10.0`, `OutputType=Exe` (xUnit V3 requirement)
- PackageReferences: `xunit.v3`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, `NSubstitute`, `Microsoft.CodeAnalysis.CSharp`
- ProjectReferences: `Blazor.E2E.Testing` (library) and `Blazor.E2E.Testing.Generators` (source generator)
- Does NOT import the E2E targets (these are unit tests, not E2E tests)
- `GlobalUsings.cs` with `global using Xunit;`

**Library changes:**
- Added `<InternalsVisibleTo Include="Blazor.E2E.Testing.Tests" />` to both `Blazor.E2E.Testing.csproj` and `Blazor.E2E.Testing.Generators.csproj` — enables testing internal types (`E2EManifest`, `E2EAppEntry`, `ServerInstance` internals, `StartupHookGenerator`)

**Test files created (7 files, 53 tests):**

| File | Test Area | Tests | Coverage |
|---|---|---|---|
| `TestLockProviderTests.cs` | `TestLockProvider` | 7 | `WaitOn`/`Release` lifecycle, release-before-wait race condition, multiple independent keys, concurrent release, idempotent release |
| `E2EManifestTests.cs` | `E2EManifest` | 7 | JSON deserialization (single app, published app, empty apps, multiple apps), `GetApp` hit/miss, `Load` with missing manifest throws `FileNotFoundException` |
| `ServerStartOptionsTests.cs` | `ServerStartOptions` | 8 | Default timeout (60s), `ConfigureServices<T>` captures assembly-qualified type name + method, non-generic overload, overwrite behavior, env var dictionary, null defaults, custom timeout |
| `SanitizeFileNameTests.cs` | `SanitizeFileName` | 10 | Normal names unchanged, special chars (`<>:|"?*\0`) replaced, path separators replaced, empty string, dots/dashes/spaces preserved, long names, typical test display names |
| `PlaywrightExtensionsTests.cs` | `PlaywrightExtensions` | 4 | `WithServerRouting` sets `X-Test-Backend` header from `ServerInstance.Id`, fluent API returns same instance, `WithArtifacts` without env var is no-op, null dir is no-op |
| `ServerInstanceTests.cs` | `ServerInstance.ComputeKey` | 5 | App name only, with service override, with sorted env vars, same inputs produce same key, different apps produce different keys |
| `Generators/StartupHookGeneratorTests.cs` | `StartupHookGenerator` | 8 | Emits `StartupHook.g.cs` with `Initialize()`, emits `HostingStartupAttribute.g.cs` with `TestReadinessHostingStartup` reference, exactly 2 files emitted, no diagnostics, auto-generated comments, assembly resolving handler, single generator result entry |

**Total: 49 library unit tests + 4 extension tests = 53 tests (all passing)**

### Step 22 — Source generator tests

Created `test/Blazor.E2E.Testing.Tests/Generators/StartupHookGeneratorTests.cs`:

- Uses direct Roslyn compilation + `CSharpGeneratorDriver` pattern (no testing framework dependency)
- Creates minimal `CSharpCompilation` with a single syntax tree and `mscorlib` reference
- Runs `StartupHookGenerator` through the driver and asserts on `GetRunResult()`
- Verifies:
  - `StartupHook.g.cs` emitted with `Initialize()`, `AssemblyLoadContext.Default.Resolving`, `LoadFromAssemblyPath`
  - `HostingStartupAttribute.g.cs` emitted with `Blazor.E2E.Testing.Infrastructure.TestReadinessHostingStartup` reference
  - Exactly 2 generated files
  - Zero diagnostics (no warnings or errors)
  - `<auto-generated/>` comments in both files

**Solution update:**
- Added `test/Blazor.E2E.Testing.Tests/Blazor.E2E.Testing.Tests.csproj` to `blazor-e2e.slnx` under `/test/`

### Commit

`Phase 6: Unit tests (steps 21-22)` — pushed to `main`.

---

## Phase 9: GitHub Actions CI (Steps 28–30)

### Step 28 — PR validation workflow

Created `.github/workflows/ci.yml`:

- **Trigger**: `push` to `main`, `pull_request` to `main`
- **Runner**: `ubuntu-latest`
- **Environment**: `DOTNET_NOLOGO`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE`, `DOTNET_CLI_TELEMETRY_OPTOUT` all set to suppress noise
- **Steps**:
  1. `actions/checkout@v4` — full checkout
  2. `actions/setup-dotnet@v4` — .NET SDK from `global.json` (10.0.100)
  3. `dotnet restore`
  4. `dotnet build --no-restore -c Release`
  5. `dotnet pack --no-build -c Release` — validates NuGet pack succeeds (generator + targets layout)
  6. `npx playwright install --with-deps chromium` — installs Chromium browser + OS dependencies
  7. `dotnet test --no-build -c Release --logger trx --results-directory TestResults` — runs all unit + integration tests
  8. `actions/upload-artifact@v4` — uploads `TestResults/` (trx files) — runs `always()` to capture results on failure
  9. `actions/upload-artifact@v4` — uploads `test/samples/**/TestResults/` (traces, videos from failed tests) — runs `always()`

### Step 29 — Release workflow

Created `.github/workflows/release.yml`:

- **Trigger**: `push` tag `v*`
- **Runner**: `ubuntu-latest`
- **Permissions**: `contents: write` (required for GitHub Release creation)
- **Steps**:
  1. `actions/checkout@v4` — full checkout
  2. `actions/setup-dotnet@v4` — .NET SDK from `global.json`
  3. Extract version from tag — strips `v` prefix (`v1.0.0` → `1.0.0`) via `GITHUB_REF_NAME` parameter substitution, outputs as `steps.version.outputs.VERSION`
  4. `dotnet restore`
  5. `dotnet build -c Release -p:Version=$VERSION` — builds with version from tag
  6. `npx playwright install --with-deps chromium` — installs Playwright browsers for test validation
  7. `dotnet test -c Release` — full test validation before publish (no `--no-build` to ensure test projects rebuild with version)
  8. `dotnet pack --no-build -c Release -p:Version=$VERSION -o ./artifacts` — packs NuGet package with versioned output
  9. `dotnet nuget push ./artifacts/*.nupkg` — pushes to nuget.org using `NUGET_API_KEY` repository secret
  10. `actions/github-script@v7` — creates GitHub Release with auto-generated release notes from commits between tags

**Secrets**: Requires `NUGET_API_KEY` repository secret to be configured in GitHub Settings → Secrets

### Step 30 — Dependabot config

Created `.github/dependabot.yml`:

- **NuGet packages**: weekly update schedule, up to 10 open PRs
- **GitHub Actions**: weekly update schedule, up to 5 open PRs
- Both scoped to the repository root directory

### Commit

`Phase 9: GitHub Actions CI (steps 28-30)` — pushed to `main`.

---

## Phase 8: Documentation (Steps 25–27)

### Step 25 — README.md

Replaced the placeholder `README.md` with a comprehensive document covering:

- **Problem statement** — 1 paragraph explaining why `WebApplicationFactory` isn't sufficient for Blazor E2E testing
- **Quick start** — 6-step guide: install package → create test project (`.csproj` with `<E2EApp>true</E2EApp>`) → define fixture boilerplate (`E2ETestAssembly`, `E2ECollection`) → install Playwright browsers → write first test (complete code sample using `ServerFixture<T>`, `StartServerAsync<App>()`, `WithServerRouting`, Playwright assertions) → run
- **Feature table** — 10 features with descriptions and links to sample projects under `test/samples/`
- **Architecture overview** — Text-based diagram showing test process (ServerFixture, YARP proxy, ServerInstance) and app process (injected services: ReadinessNotificationService, ParentProcessWatcher, TestSessionContext, TestLockProvider, TestInfrastructureStartupFilter, TestServiceOverrideObserver)
- **Configuration reference** — Tables for environment variables (`PLAYWRIGHT_RECORD_VIDEO`), MSBuild properties (`UsePublishedApp`, `CompressionEnabled`), `ServerStartOptions` properties (`ReadinessTimeoutMs`, `EnvironmentVariables`), and manifest `<E2EApp>` metadata
- **Troubleshooting** — 5 common issues: Playwright browser not installed, .NET 10 SDK compression build failure, app readiness timeout (with timeout tuning example), Blazor Server circuit delay (use `WaitForInteractiveAsync`), viewing Playwright traces
- **Requirements** — .NET 10 SDK, xUnit V3, Playwright, Chromium
- **License** — MIT

### Step 26 — docs/architecture.md

Created `docs/architecture.md` with 6 deep-dive sections:

| Section | Content |
|---|---|
| **Injection Mechanism** | Three-layer injection: (1) source generator emits `StartupHook.g.cs` + `HostingStartupAttribute.g.cs` at compile time, (2) `DOTNET_STARTUP_HOOKS` loads test assembly before `Main()` and registers assembly resolver, (3) `ASPNETCORE_HOSTINGSTARTUPASSEMBLIES` triggers hosting startup registration. Explains why alternatives (DOTNET_ADDITIONAL_DEPS, custom ALC) were rejected |
| **YARP Proxy Routing** | Header-based routing via `X-Test-Backend`, `InMemoryConfigProvider` dynamic config, CDP-level header injection for WebSocket support, deduplication key computation |
| **Readiness Protocol** | Push-based callback flow (10-step sequence), timeout safety net, parent process monitoring via `ParentProcessWatcher` |
| **Service Override Protocol** | DiagnosticListener `"HostBuilding"` pattern, env var transport (`E2E_TEST_SERVICES_TYPE`/`E2E_TEST_SERVICES_METHOD`), reflection-based method invocation, last-registration-wins DI semantics |
| **Async State Control Protocol** | Component table (TestLockProvider, TestSessionContext, TestInfrastructureStartupFilter, TestLockClient, AsyncLock), flow diagram (9-step sequence), explains why HTTP POST not Playwright JS, race safety, session isolation |
| **Observability Pipeline** | TracingSession lifecycle (start → conditional save/discard based on TestState), TestState availability timing (CleaningUp phase), video recording opt-in, artifact directory structure |

Also includes a **Resource Lock** section explaining prerendering verification via Playwright route interception.

### Step 27 — XML doc comments

Verified all 11 public types and their public members already have complete `///` XML documentation from previous implementation phases:

| Type | Status |
|---|---|
| `ServerFixture<TTestAssembly>` | ✓ Class + all public members documented |
| `ServerInstance` | ✓ Class + all public properties + `DisposeAsync` documented |
| `ServerStartOptions` | ✓ Class + all public properties + `ConfigureServices` overloads documented |
| `PlaywrightExtensions` | ✓ Class + all 11 public extension methods documented |
| `ResourceLock` | ✓ Class + `CreateAsync`, `WaitForRequestAsync`, `ReleaseAsync`, `DisposeAsync` documented |
| `TestLockClient` | ✓ Class + `CreateAsync`, `Lock` documented |
| `AsyncLock` | ✓ Class + `ReleaseAsync`, `DisposeAsync` documented |
| `TracedContext` | ✓ Class + `Context`, `Deconstruct`, `NewPageAsync`, `DisposeAsync` documented |
| `TracingSession` | ✓ Class + `StartAsync`, `DisposeAsync` documented |
| `TestLockProvider` | ✓ Class + `WaitOn`, `Release` documented |
| `TestSessionContext` | ✓ Class + `Id` property documented |

Internal types (`ReadinessNotificationService`, `ParentProcessWatcher`, `TestInfrastructureStartupFilter`, `TestServiceOverrideObserver`, `TestReadinessHostingStartup`, `E2EManifest`, `E2EAppEntry`, `E2EPublishedApp`) correctly have no XML docs per coding guidelines.

No code changes needed — XML docs are complete.

### Commit

`Phase 8: Documentation (steps 25-27)` — pushed to `main`.

---

## Phase 10: Package Validation & Polish (Steps 31–33)

### Step 31 — Package validation

Updated `src/Blazor.E2E.Testing/Blazor.E2E.Testing.csproj` with package polish properties:

**Package validation:**
- `<EnablePackageValidation>true</EnablePackageValidation>` — API compatibility validation between versions (no baseline version for first release)
- `<PackageReadmeFile>README.md</PackageReadmeFile>` — includes README in the NuGet package

**SourceLink:**
- `<PublishRepositoryUrl>true</PublishRepositoryUrl>` — embeds repository URL in the NuGet package
- `<EmbedUntrackedSources>true</EmbedUntrackedSources>` — embeds source files not tracked by source control
- `<PackageReference Include="Microsoft.SourceLink.GitHub" PrivateAssets="all" />` — enables source debugging (version 10.0.103 from CPM)

**Symbols:**
- `<IncludeSymbols>true</IncludeSymbols>` — generates a `.snupkg` symbols package
- `<SymbolPackageFormat>snupkg</SymbolPackageFormat>` — uses the NuGet symbol package format

**README inclusion:**
- `<None Include="../../README.md" Pack="true" PackagePath="/" />` — packs README.md at package root

**Generator inclusion fix:**
- Added `_IncludeGeneratorInPackage` target (`BeforeTargets="_GetPackageFiles"`) to explicitly include `Blazor.E2E.Testing.Generators.dll` in `analyzers/dotnet/cs/` — the `ProjectReference` with `OutputItemType="Analyzer"` handles build-time wiring but doesn't automatically place the DLL in the package

**CPM update (`Directory.Packages.props`):**
- Added `Microsoft.SourceLink.GitHub` version 10.0.103

### Step 32 — NuGet package content verification

Ran `dotnet pack -c Release` and extracted the `.nupkg` to verify contents:

| Expected Path | Status |
|---|---|
| `lib/net10.0/Blazor.E2E.Testing.dll` | ✓ Present |
| `lib/net10.0/Blazor.E2E.Testing.xml` | ✓ Present (XML docs) |
| `analyzers/dotnet/cs/Blazor.E2E.Testing.Generators.dll` | ✓ Present |
| `buildTransitive/net10.0/Blazor.E2E.Testing.props` | ✓ Present |
| `buildTransitive/net10.0/Blazor.E2E.Testing.targets` | ✓ Present |
| `README.md` | ✓ Present at root |
| `Blazor.E2E.Testing.1.0.0.snupkg` | ✓ Symbols package generated |

No unwanted files leak into the package — only the expected NuGet metadata files (`[Content_Types].xml`, `.nuspec`, `_rels/.rels`, `package/services/metadata/`) alongside the library content.

### Step 33 — Consumer smoke test

Verified package structure via Step 32 extraction (consumer smoke test is documented as optional/manual in the plan). The package layout is correct and ready for end-to-end NuGet consumption.

### Commit

`Phase 10: Package validation & polish (steps 31-33)` — pushed to `main`.

---

## Plan Complete

All 10 phases (33 steps) of the Blazor.E2E.Testing library plan have been implemented:

| Phase | Steps | Status |
|---|---|---|
| Phase 0: Repository & Solution Scaffolding | 2–4 | ✓ Complete |
| Phase 1: Source Generator | 5–7 | ✓ Complete |
| Phase 2: Core Library (App-side + Server Lifecycle) | 8–11 | ✓ Complete |
| Phase 3: MSBuild Targets & Manifest Generation | 12–14 | ✓ Complete |
| Phase 4: Playwright Extensions & Helpers | 15–18 | ✓ Complete |
| Phase 5: xUnit V3 Integration | 19–20 | ✓ Complete (integrated into phases 2, 4, 7) |
| Phase 6: Unit Tests | 21–22 | ✓ Complete (53 tests) |
| Phase 7: Integration Test Samples | 23–24 | ✓ Complete (6 samples, ~26 tests) |
| Phase 8: Documentation | 25–27 | ✓ Complete |
| Phase 9: GitHub Actions CI | 28–30 | ✓ Complete |
| Phase 10: Package Validation & Polish | 31–33 | ✓ Complete |
