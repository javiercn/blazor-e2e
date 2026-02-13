namespace Blazor.E2E.Testing.Infrastructure;

// Scoped service populated by TestInfrastructureStartupFilter middleware.
// Reads the "test-session-id" cookie from the request and exposes it to
// any service in the request's DI scope (e.g., a test service override
// that uses TestLockProvider with session-scoped lock keys).
//
// Always registered by the hosting startup; no-op when the cookie is absent.
internal class TestSessionContext
{
    public string? Id { get; set; }
}
