# Blazor.E2E.Testing

Cross-render-mode end-to-end testing library for Blazor applications using Playwright, xUnit V3, and YARP.

## Problem

`WebApplicationFactory` only supports in-process hosting and cannot test Blazor WebAssembly or Auto render modes, nor can it drive a real browser. Developers who need true E2E tests — navigating pages, clicking buttons, verifying streaming rendering, testing enhanced navigation — must build substantial infrastructure from scratch: process-based server hosting, deterministic readiness detection, reverse-proxy routing, cross-process service overrides, Blazor interactivity detection, and test observability. **Blazor.E2E.Testing** packages all of this into a single NuGet package that requires zero changes to the application under test.

## Quick Start

### 1. Install the package

```bash
dotnet add package Blazor.E2E.Testing
```

### 2. Create a test project

```xml
<!-- MyApp.E2E.Tests.csproj -->
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <IsPackable>false</IsPackable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Blazor.E2E.Testing" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
    <PackageReference Include="Microsoft.Playwright.Xunit.v3" Version="1.58.0" />
    <PackageReference Include="xunit.v3" Version="3.2.2" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="../MyApp/MyApp.csproj">
      <E2EApp>true</E2EApp>
    </ProjectReference>
  </ItemGroup>

</Project>
```

> The `<E2EApp>true</E2EApp>` metadata marks the project reference as an app to test. The library's MSBuild targets auto-generate a manifest with project paths at build time.

### 3. Define the fixture boilerplate

```csharp
// Fixtures/E2ETestAssembly.cs
public class E2ETestAssembly;

// Fixtures/E2ECollection.cs
[CollectionDefinition(nameof(E2ECollection))]
public class E2ECollection : ICollectionFixture<ServerFixture<E2ETestAssembly>>;
```

### 4. Install Playwright browsers

```bash
dotnet build
pwsh bin/Debug/net10.0/playwright.ps1 install --with-deps chromium firefox webkit
```

### 5. Write your first test

```csharp
using Blazor.E2E.Testing.Infrastructure;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit.v3;
using MyApp.Components;
using MyApp.E2E.Tests.Fixtures;
using Xunit;

[Collection(nameof(E2ECollection))]
public class HomePageTests : BrowserTest
{
    private readonly ServerFixture<E2ETestAssembly> _fixture;
    private ServerInstance _server = null!;

    public HomePageTests(ServerFixture<E2ETestAssembly> fixture)
    {
        _fixture = fixture;
    }

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _server = await _fixture.StartServerAsync<App>();
    }

    [Fact]
    public async Task HomePage_DisplaysTitle()
    {
        // NewTracedContextAsync creates a browser context with YARP routing,
        // automatic tracing, and conditional artifact retention (saved on failure,
        // discarded on pass).
        await using var ctx = await this.NewTracedContextAsync(_server);
        var page = await ctx.NewPageAsync();

        await page.GotoAsync(_server.TestUrl);

        await Expect(page).ToHaveTitleAsync("Home");
    }

    [Fact]
    public async Task Counter_IncrementsOnClick()
    {
        await using var ctx = await this.NewTracedContextAsync(_server);
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{_server.TestUrl}/counter");

        // WaitForInteractiveAsync detects when Blazor's event handlers are
        // attached to the element (works for Server, WebAssembly, and Auto).
        await page.WaitForInteractiveAsync("button.btn-primary");

        await page.GetByRole(AriaRole.Button, new() { Name = "Click me" }).ClickAsync();

        await Expect(page.Locator("p[role='status']")).ToHaveTextAsync("Current count: 1");
    }
}
```

### 6. Run

```bash
# Default browser (chromium)
dotnet test

# Specific browser
dotnet test -- Playwright.BrowserName=firefox
dotnet test -- Playwright.BrowserName=webkit
```

## Features

| Feature | Description | Sample |
|---|---|---|
| **Process-based hosting** | Apps launch as external processes via `dotnet run` or published exe — zero app changes | [MinimalApp](test/samples/MinimalApp.E2E.Tests/) |
| **Cross-process service overrides** | Replace DI services across process boundaries (like WAF's `ConfigureTestServices`) | [ServiceOverridesApp](test/samples/ServiceOverridesApp.E2E.Tests/) |
| **All render modes** | SSR, Interactive Server, Interactive WebAssembly, and Interactive Auto | [RenderModesApp](test/samples/RenderModesApp.E2E.Tests/) |
| **Published app testing** | Build-time publish for ~2x faster startup in CI | [PublishedApp](test/samples/PublishedApp.E2E.Tests/) |
| **Async state control** | Deterministic streaming/loading verification via `TestLockClient` | [AsyncStateApp](test/samples/AsyncStateApp.E2E.Tests/) |
| **Prerendering verification** | Hold Blazor scripts via `ResourceLock` to verify SSR content | [AsyncStateApp](test/samples/AsyncStateApp.E2E.Tests/) |
| **Enhanced navigation** | Detect Blazor's `enhancedload` DOM patching events | [AsyncStateApp](test/samples/AsyncStateApp.E2E.Tests/) |
| **Test observability** | Always-on tracing with conditional artifact retention | [ObservabilityApp](test/samples/ObservabilityApp.E2E.Tests/) |
| **Multi-browser** | Run the same tests against Chromium, Firefox, and WebKit | All samples |
| **YARP proxy routing** | Header-based routing supports multiple app instances per test collection | All samples |
| **Push-based readiness** | App POSTs to callback URL when started — no polling | All samples |

## API Guide

### Cross-Process Service Overrides

Replace DI services in the app process from your test code — the cross-process equivalent of `WebApplicationFactory.ConfigureTestServices`.

```csharp
// 1. Define a static override method in the test project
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

The method must be `static` and accept `IServiceCollection`. A Roslyn analyzer validates this at compile time:
- **E2E001**: Method not found or wrong signature
- **E2E002**: Non-constant method name
- **E2E003**: Method must be static

Different override methods launch separate app instances (deduplication by app name + options).

### Deterministic Async State Control

Test streaming rendering by holding server-side data with `TestLockClient`:

```csharp
[Fact]
public async Task WeatherPage_ShowsLoadingThenData()
{
    var context = await NewContext(new BrowserNewContextOptions().WithServerRouting(_server));
    var locks = await TestLockClient.CreateAsync(_server, context);
    var page = await context.NewPageAsync();

    // Navigate — the server holds data while the lock is active
    var navigationTask = page.GotoAsync($"{_server.TestUrl}/weather",
        new() { WaitUntil = WaitUntilState.Load });

    await using (locks.Lock("weather-data"))
    {
        // Verify loading state while data is held
        await Expect(page.Locator("p em", new() { HasText = "Loading..." })).ToBeVisibleAsync();
        await Expect(page.Locator("table.table")).Not.ToBeVisibleAsync();
    }
    // Lock disposed — data flows, streaming completes

    await navigationTask;
    await Expect(page.Locator("table.table")).ToBeVisibleAsync();
}
```

The app-side service override uses `TestLockProvider.WaitOn(key)` to block until the test releases the lock. See the [AsyncStateApp sample](test/samples/AsyncStateApp.E2E.Tests/) for the full pattern.

### Prerendering Verification with ResourceLock

Verify SSR content before Blazor boots by holding the Blazor script:

```csharp
[Fact]
public async Task Prerendered_Content_VisibleBeforeBlazorBoots()
{
    var page = await context.NewPageAsync();

    // Hold the Blazor script — prevents Blazor from booting
    await using var blazorScript = await ResourceLock.CreateAsync(
        page, new Regex(@"blazor\.web.*\.js"));

    // Navigate — only SSR HTML loads
    await page.GotoAsync(url, new() { WaitUntil = WaitUntilState.Commit });
    await blazorScript.WaitForRequestAsync();

    // Assert prerendered content (Blazor hasn't started yet)
    await Expect(page.Locator("h1")).ToHaveTextAsync("Counter");

    // Release — Blazor boots, components become interactive
    await blazorScript.ReleaseAsync();
    await page.WaitForInteractiveAsync("button.btn-primary");
}
```

### Blazor Interactivity Helpers

```csharp
// Wait for Blazor's global object to exist
await page.WaitForBlazorAsync();

// Wait for event handlers to be attached to a specific element
await page.WaitForInteractiveAsync("button.btn-primary");

// Wait for enhanced navigation to complete
var navTask = page.WaitForEnhancedNavigationAsync();
await page.GetByRole(AriaRole.Link, new() { Name = "Counter" }).ClickAsync();
await navTask;

// Or use the convenience overload
await page.WaitForEnhancedNavigationAsync(async () =>
{
    await page.GetByRole(AriaRole.Link, new() { Name = "Counter" }).ClickAsync();
});
```

### Test Observability

Always-on tracing with conditional artifact retention — traces are saved on failure and discarded on success:

```csharp
// Recommended: NewTracedContextAsync handles routing + tracing + artifacts
await using var ctx = await this.NewTracedContextAsync(_server);
var page = await ctx.NewPageAsync();
```

Lower-level API for custom control:

```csharp
var context = await NewContext(
    new BrowserNewContextOptions()
        .WithServerRouting(_server)
        .WithArtifacts(artifactDir));

await using var tracing = await context.TraceAsync(artifactDir);
```

Artifacts are saved to `test-artifacts/<TestDisplayName>/`:
- `trace.zip` — Playwright trace (always on failure)
- `video-*.webm` — Video (only when `PLAYWRIGHT_RECORD_VIDEO=1`)

## Architecture Overview

```
┌─────────────────────────────────────────────────────────────────────────┐
│  Test Process (xUnit V3 + Playwright)                                   │
│                                                                         │
│  ┌─────────────────────────────────────────────────────────────────┐    │
│  │ ServerFixture<TTestAssembly> (collection fixture)               │    │
│  │                                                                 │    │
│  │  ┌──────────────────────┐   ┌─────────────────────────────┐    │    │
│  │  │  YARP Reverse Proxy  │   │  ServerInstance(s)           │    │    │
│  │  │  (dynamic port)      │   │  - Launch via dotnet run     │    │    │
│  │  │                      │   │    or published exe           │    │    │
│  │  │  Routes by           │   │  - Set env vars:             │    │    │
│  │  │  X-Test-Backend      │──▶│    DOTNET_STARTUP_HOOKS      │    │    │
│  │  │  header              │   │    HOSTING_STARTUP_ASSEMBLIES │    │    │
│  │  │                      │   │    E2E_READY_URL              │    │    │
│  │  │  /_ready/{token}     │◀──│  - Awaits readiness callback │    │    │
│  │  │  callback endpoint   │   │                               │    │    │
│  │  └──────────────────────┘   └─────────────────────────────┘    │    │
│  └─────────────────────────────────────────────────────────────────┘    │
│                                                                         │
│  ┌─────────────────────────────────────────────────────────────────┐    │
│  │ BrowserTest (Playwright)                                        │    │
│  │  - ExtraHTTPHeaders: X-Test-Backend → server.Id                 │    │
│  │  - Tracing, video, artifact retention                           │    │
│  └─────────────────────────────────────────────────────────────────┘    │
└─────────────────────────────────────────────────────────────────────────┘

┌─────────────────────────────────────────────────────────────────────────┐
│  App Process (Blazor)                                                   │
│                                                                         │
│  Injected via DOTNET_STARTUP_HOOKS + ASPNETCORE_HOSTINGSTARTUPASSEMBLIES│
│  ┌──────────────────────────────────────────────────────────────────┐   │
│  │ TestReadinessHostingStartup                                      │   │
│  │  - ReadinessNotificationService (POST to /_ready/{token})        │   │
│  │  - ParentProcessWatcher (auto-terminate on test crash)           │   │
│  │  - TestSessionContext (scoped, from test-session-id cookie)      │   │
│  │  - TestLockProvider (async gates for streaming control)          │   │
│  │  - TestInfrastructureStartupFilter (middleware for locks)        │   │
│  │  - TestServiceOverrideObserver (DiagnosticListener overrides)    │   │
│  └──────────────────────────────────────────────────────────────────┘   │
└─────────────────────────────────────────────────────────────────────────┘
```

For detailed architecture documentation, see [docs/architecture.md](docs/architecture.md).

## Configuration Reference

### Environment Variables

| Variable | Default | Description |
|---|---|---|
| `PLAYWRIGHT_RECORD_VIDEO` | *(unset)* | Set to `1` to enable video recording for all tests. Videos are saved to the artifact directory and discarded on test pass. |

### MSBuild Properties

| Property | Default | Description |
|---|---|---|
| `UsePublishedApp` | `false` | When `true`, apps are published at build time and launched from the published output (~2x faster startup). |
| `CompressionEnabled` | `false` | Set by the library's props file. Workaround for the .NET 10 SDK `ApplyCompressionNegotiation` build failure when publishing Blazor apps. |

### `ServerStartOptions` Properties

| Property | Default | Description |
|---|---|---|
| `ReadinessTimeoutMs` | `60000` | Maximum time (ms) to wait for the app to signal readiness. Increase for WASM apps on slow CI runners. |
| `EnvironmentVariables` | `{}` | Additional env vars passed to the app process. Overrides manifest-defined variables. |

### Manifest `<E2EApp>` Metadata

Add `<E2EApp>true</E2EApp>` to any `<ProjectReference>` to include it in the E2E manifest:

```xml
<ProjectReference Include="../MyApp/MyApp.csproj">
  <E2EApp>true</E2EApp>
</ProjectReference>
```

## Multi-Browser Testing

Tests run against Chromium by default. Pass `Playwright.BrowserName` via runsettings to select a different browser:

```bash
# Chromium (default)
dotnet test

# Firefox
dotnet test -- Playwright.BrowserName=firefox

# WebKit (Safari engine)
dotnet test -- Playwright.BrowserName=webkit
```

### CI Matrix

The [CI workflow](.github/workflows/ci.yml) runs E2E tests against all three browsers using a matrix strategy:

```yaml
strategy:
  fail-fast: false
  matrix:
    browser: [chromium, firefox, webkit]
```

Each browser runs in a separate job with per-browser caching and artifact upload.

## Troubleshooting

### Playwright browser not installed

```
Error: Executable doesn't exist at /path/to/chromium
```

Install browsers after building the test project:

```bash
pwsh bin/Debug/net10.0/playwright.ps1 install --with-deps chromium firefox webkit
```

### .NET 10 SDK compression build failure

```
error MSB4018: "ApplyCompressionNegotiation" task failed
```

The library's MSBuild props file automatically sets `<CompressionEnabled>false</CompressionEnabled>` to work around this known .NET 10 SDK bug. If you import the props manually, ensure it is imported **before** the `<PropertyGroup>` that might re-enable compression:

```xml
<Import Project="path/to/Blazor.E2E.Testing.props" />
```

### App readiness timeout

```
TimeoutException: App 'MyApp' did not signal readiness within 60000ms.
```

**Possible causes:**
- The app failed to start (check console output prefixed with `[AppName:Id]`)
- The app is slow to start (increase `ReadinessTimeoutMs` in `ServerStartOptions`)
- The app doesn't use standard ASP.NET Core hosting (`WebApplication.CreateBuilder()`)

```csharp
_server = await _fixture.StartServerAsync<App>(options =>
{
    options.ReadinessTimeoutMs = 120_000; // 2 minutes for slow CI
});
```

### Counter click doesn't work (Blazor Server circuit delay)

Interactive Server components render immediately via SSR but become interactive only after the SignalR circuit connects. Use `WaitForInteractiveAsync` to wait for Blazor's event handlers to be attached:

```csharp
await page.GotoAsync($"{_server.TestUrl}/counter");
await page.WaitForInteractiveAsync("button.btn-primary");
await page.GetByRole(AriaRole.Button, new() { Name = "Click me" }).ClickAsync();
```

### Viewing Playwright traces

Failed tests save a `trace.zip` in the artifact directory. View it with:

```bash
pwsh bin/Debug/net10.0/playwright.ps1 show-trace test-artifacts/MyTest/trace.zip
```

## Requirements

- .NET 10 SDK or later
- xUnit V3 (`xunit.v3` 3.2.2+)
- `Microsoft.Playwright.Xunit.v3` 1.58.0+
- Playwright browsers (Chromium, Firefox, WebKit) installed via the `playwright.ps1` script in the test project's output directory

## License

MIT
