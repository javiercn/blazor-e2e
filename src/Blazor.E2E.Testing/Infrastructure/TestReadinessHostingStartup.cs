using System.Diagnostics;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Blazor.E2E.Testing.Infrastructure;

// Injected into the Blazor app via ASPNETCORE_HOSTINGSTARTUPASSEMBLIES env var.
// Adds:
//   - Readiness notification service that POSTs to the test harness when the app starts
//   - Parent PID watcher for auto-termination on test crash
//   - TestSessionContext + TestLockProvider + middleware for deterministic async state control
//   - Static method service overrides (when E2E_TEST_SERVICES_TYPE + E2E_TEST_SERVICES_METHOD are set)
//
// The [assembly: HostingStartup] attribute is NOT in this file — it is emitted by the
// source generator into the consuming test assembly.
internal class TestReadinessHostingStartup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.AddHostedService<ReadinessNotificationService>();
            services.AddHostedService<ParentProcessWatcher>();

            // Test infrastructure: session context, lock provider, and middleware.
            // Always registered; no-op when tests don't use them.
            services.AddScoped<TestSessionContext>();
            services.AddSingleton<TestLockProvider>();
            services.AddTransient<IStartupFilter, TestInfrastructureStartupFilter>();
        });

        // Wire up service overrides if the env vars are set
        var overrideTypeName = Environment.GetEnvironmentVariable("E2E_TEST_SERVICES_TYPE");
        var overrideMethodName = Environment.GetEnvironmentVariable("E2E_TEST_SERVICES_METHOD");

        if (!string.IsNullOrEmpty(overrideTypeName) && !string.IsNullOrEmpty(overrideMethodName))
        {
            var type = Type.GetType(overrideTypeName)
                ?? throw new InvalidOperationException(
                    $"Could not resolve service override type '{overrideTypeName}'. " +
                    "Ensure the type name is assembly-qualified and the assembly is loadable.");

            var method = type.GetMethod(overrideMethodName,
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                    null, [typeof(IServiceCollection)], null)
                ?? throw new InvalidOperationException(
                    $"Could not find static method '{overrideMethodName}(IServiceCollection)' on type '{type.FullName}'.");

            Action<IServiceCollection> configureServices = services =>
            {
                method.Invoke(null, [services]);
            };

            DiagnosticListener.AllListeners.Subscribe(
                new TestServiceOverrideObserver(configureServices));
        }
    }
}
