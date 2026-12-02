namespace Gannet.TestSupport;

public static class Waiting
{
    /// <summary>
    /// Waits for an in-process state that has no signal of its own to wait on, by handing the scheduler a turn between looks. It never sleeps, and the
    /// limit is a hang guard only: it ends a test that would otherwise wait for ever.
    /// </summary>
    public static async Task YieldUntilAsync(Func<bool> condition)
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (!condition())
        {
            guard.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }
}
