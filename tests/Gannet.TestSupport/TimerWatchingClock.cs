using Microsoft.Extensions.Time.Testing;

namespace Gannet.TestSupport;

/// <summary>
/// A <see cref="FakeTimeProvider"/> that tells a test when code has asked for its timers, so the test advances the clock only once the deadline
/// it is about exists. Nothing waits on the real clock.
/// </summary>
public sealed class TimerWatchingClock : FakeTimeProvider
{
    private readonly object sync = new();
    private readonly List<(int Count, TimeSpan? Due, TaskCompletionSource Signal)> waiters = [];
    private readonly List<TimeSpan> dues = [];
    private int created;

    /// <summary>The number of timers made so far, including the ones behind a <see cref="CancellationTokenSource"/> with a time limit.</summary>
    public int TimersCreated
    {
        get
        {
            lock (sync)
            {
                return created;
            }
        }
    }

    /// <summary>Completes once at least <paramref name="count"/> timers have been made in all.</summary>
    public Task WhenTimersCreated(int count) => WhenTimersCreated(count, null);

    /// <summary>Completes once at least <paramref name="count"/> timers that were set to fire after <paramref name="due"/> have been made in all.</summary>
    public Task WhenTimersCreated(int count, TimeSpan? due)
    {
        lock (sync)
        {
            if (Count(due) >= count)
            {
                return Task.CompletedTask;
            }

            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Add((count, due, signal));
            return signal.Task;
        }
    }

    private int Count(TimeSpan? due) => due is null ? created : dues.Count(d => d == due);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        List<TaskCompletionSource> ready = [];
        lock (sync)
        {
            created++;
            dues.Add(dueTime);
            for (var i = waiters.Count - 1; i >= 0; i--)
            {
                if (waiters[i].Count <= Count(waiters[i].Due))
                {
                    ready.Add(waiters[i].Signal);
                    waiters.RemoveAt(i);
                }
            }
        }

        foreach (var signal in ready)
        {
            signal.TrySetResult();
        }

        return timer;
    }
}
