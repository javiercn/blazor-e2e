using System.Diagnostics;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Blazor.E2E.Testing.Infrastructure;

/// <summary>
/// <see cref="IHostingStartup"/> that registers all E2E test infrastructure
/// services into the Blazor app under test. Injected via the
/// <c>ASPNETCORE_HOSTINGSTARTUPASSEMBLIES</c> environment variable.
/// </summary>
/// <remarks>
/// <para>Registers:</para>
/// <list type="bullet">
///   <item>Readiness notification service that POSTs to the test harness when the app starts</item>
///   <item>Parent PID watcher for auto-termination on test crash</item>
///   <item><see cref="TestSessionContext"/> + <see cref="TestLockProvider"/> + middleware for deterministic async state control</item>
///   <item>Static method service overrides (when <c>E2E_TEST_SERVICES_TYPE</c> + <c>E2E_TEST_SERVICES_METHOD</c> are set)</item>
/// </list>
/// <para>
/// The <c>[assembly: HostingStartup]</c> attribute is NOT in this file — it is emitted by the
/// source generator into the consuming test assembly.
/// </para>
/// </remarks>
public class TestReadinessHostingStartup : IHostingStartup
{
    /// <inheritdoc />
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
