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
