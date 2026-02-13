using System.Collections.Concurrent;

namespace Blazor.E2E.Testing.Infrastructure;

// Singleton service that provides test-controlled async gates.
// A service override calls WaitOn("key") to get a Task that blocks until the
// test releases it via POST /_test/lock/release?key=... through the YARP proxy.
//
// Typical lock key convention: "{sessionId}:{lockName}" where sessionId
// comes from TestSessionContext and lockName is chosen by the test class.
//
// Always registered by the hosting startup. No-op if never called.
internal class TestLockProvider
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _locks = new();

    // Returns a Task that completes when Release(key) is called.
    // Calling WaitOn with the same key multiple times returns the same Task.
    internal Task WaitOn(string key)
    {
        var tcs = _locks.GetOrAdd(key,
            _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        return tcs.Task;
    }

    // Completes the Task returned by WaitOn(key).
    // If WaitOn hasn't been called yet, pre-creates a completed TCS so
    // the subsequent WaitOn returns immediately (race-safe).
    // Returns true if the TCS was newly completed by this call.
    internal bool Release(string key)
    {
        var tcs = _locks.GetOrAdd(key,
            _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        return tcs.TrySetResult();
    }
}
