using LiveWallpaper.Core.Diagnostics;

namespace LiveWallpaper.Core.Lights;

/// <summary>
/// Runs expensive work (bulb detection) off the caller's thread, debounced, latest request wins.
/// The work runs on the timer's thread (a thread-pool thread for <see cref="TimeProvider.System"/>), one run at a time.
/// A newer request cancels the token of a run in progress, and that run's result is never published.
/// </summary>
public sealed class DetectionScheduler<TInput, TResult> : IDisposable
{
    private readonly Lock _gate = new();
    private readonly TimeSpan _debounce;
    private readonly Func<TInput, CancellationToken, TResult> _work;
    private readonly Action<TResult> _publish;
    private readonly ITimer _timer;
    private Box? _pending;
    private bool _isDue;
    private CancellationTokenSource? _running;
    private bool _isDisposed;

    /// <param name="debounce">How long requests must stop arriving before the latest one runs.</param>
    /// <param name="work">The work. It should check the token between expensive steps; it runs on a worker thread.</param>
    /// <param name="publish">Receives the result of a run nothing superseded. Called on the worker thread, under the scheduler's lock, so keep it quick.</param>
    /// <param name="time">The clock and timers.</param>
    public DetectionScheduler(TimeSpan debounce, Func<TInput, CancellationToken, TResult> work, Action<TResult> publish, TimeProvider time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(debounce, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(time);
        _debounce = debounce;
        _work = work;
        _publish = publish;
        _timer = time.CreateTimer(_ => OnDue(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Asks for a run with this input after the debounce. Replaces any request still waiting and cancels a run in progress. Ignored after <see cref="Dispose"/>.</summary>
    public void Request(TInput input) => Schedule(input, _debounce);

    /// <summary>
    /// As <see cref="Request"/>, but the run starts as soon as the timer's thread picks it up, without the debounce: for a
    /// first request that no burst of edits can follow yet. A later <see cref="Request"/> still replaces it.
    /// </summary>
    public void RequestNow(TInput input) => Schedule(input, TimeSpan.Zero);

    private void Schedule(TInput input, TimeSpan delay)
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }
            _pending = new Box(input);
            _isDue = false;
            _running?.Cancel();
            _timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Drops any waiting request and cancels a run in progress; nothing is published afterwards. A run already in progress finishes on its own thread.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }
            _isDisposed = true;
            _pending = null;
            _running?.Cancel();
        }
        _timer.Dispose();
    }

    private void OnDue()
    {
        Run? next;
        lock (_gate)
        {
            if (_isDisposed || _pending is null)
            {
                return;
            }
            _isDue = true;
            if (_running is not null)
            {
                // One run at a time: the run in progress starts this one when it ends.
                return;
            }
            next = TakeRun();
        }
        while (next is not null)
        {
            next = Execute(next);
        }
    }

    /// <summary>Runs the work once, publishes its result if nothing superseded it, and returns the next run if one is due.</summary>
    private Run? Execute(Run run)
    {
        try
        {
            var result = _work(run.Input, run.Cancellation.Token);
            lock (_gate)
            {
                if (!_isDisposed && !run.Cancellation.IsCancellationRequested)
                {
                    _publish(result);
                }
            }
        }
        catch (OperationCanceledException) when (run.Cancellation.IsCancellationRequested)
        {
            // Superseded or disposed: the newer request (if any) runs next.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("detection", "event=run-failed", ex);
        }

        lock (_gate)
        {
            _running = null;
            run.Cancellation.Dispose();
            return !_isDisposed && _pending is not null && _isDue ? TakeRun() : null;
        }
    }

    // Callers hold _gate and have checked that _pending is set.
    private Run TakeRun()
    {
        var input = _pending is { } pending ? pending.Value : throw new InvalidOperationException("No request is waiting.");
        _pending = null;
        _isDue = false;
        _running = new CancellationTokenSource();
        return new Run(input, _running);
    }

    private sealed record Box(TInput Value);

    private sealed record Run(TInput Input, CancellationTokenSource Cancellation);
}
