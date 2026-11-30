using LiveWallpaper.Core.Lights;

namespace LiveWallpaper.Core.Tests.Lights;

public sealed class DetectionSchedulerTests
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    /// <summary>A scheduler over int inputs whose work records each run and returns input × 10. The ManualTimeProvider runs it synchronously.</summary>
    private sealed class Harness : IDisposable
    {
        private int _inFlight;

        public Harness()
        {
            Scheduler = new DetectionScheduler<int, int>(Debounce, Work, Published.Add, Time);
        }

        public ManualTimeProvider Time { get; } = new();

        public List<int> Runs { get; } = [];

        public List<int> Published { get; } = [];

        public int MaxInFlight { get; private set; }

        /// <summary>Called in the middle of a run, with its input and token, to simulate what happens while detection is busy.</summary>
        public Action<int, CancellationToken>? DuringWork { get; set; }

        public DetectionScheduler<int, int> Scheduler { get; }

        public void Dispose() => Scheduler.Dispose();

        private int Work(int input, CancellationToken token)
        {
            _inFlight++;
            MaxInFlight = Math.Max(MaxInFlight, _inFlight);
            Runs.Add(input);
            try
            {
                DuringWork?.Invoke(input, token);
                return input * 10;
            }
            finally
            {
                _inFlight--;
            }
        }
    }

    [Fact]
    public void Request_Debounces()
    {
        using var harness = new Harness();

        harness.Scheduler.Request(1);
        harness.Time.Advance(TimeSpan.FromMilliseconds(50));
        harness.Scheduler.Request(2);
        harness.Time.Advance(TimeSpan.FromMilliseconds(50));
        harness.Scheduler.Request(3);
        harness.Time.Advance(Debounce - TimeSpan.FromMilliseconds(1));
        Assert.Empty(harness.Runs);

        harness.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal([3], harness.Runs);
        Assert.Equal([30], harness.Published);
    }

    [Fact]
    public void RequestNow_RunsWithoutTheDebounce()
    {
        using var harness = new Harness();

        harness.Scheduler.RequestNow(1);
        harness.Time.Advance(TimeSpan.Zero);

        Assert.Equal([1], harness.Runs);
        Assert.Equal([10], harness.Published);
    }

    [Fact]
    public void RequestNow_ThenRequest_DebouncesTheLatest()
    {
        using var harness = new Harness();

        harness.Scheduler.RequestNow(1);
        harness.Scheduler.Request(2);
        harness.Time.Advance(Debounce - TimeSpan.FromMilliseconds(1));
        Assert.Empty(harness.Runs);

        harness.Time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal([2], harness.Runs);
    }

    [Fact]
    public void Request_DuringRun_CancelsAndRunsLatest()
    {
        using var harness = new Harness();
        var cancelledDuringRun = false;
        harness.DuringWork = (input, token) =>
        {
            if (input == 1)
            {
                harness.Scheduler.Request(2);
                cancelledDuringRun = token.IsCancellationRequested;
            }
        };

        harness.Scheduler.Request(1);
        harness.Time.Advance(Debounce);
        Assert.True(cancelledDuringRun);
        Assert.Equal([1], harness.Runs);

        harness.Time.Advance(Debounce);

        Assert.Equal([1, 2], harness.Runs);
        Assert.Equal([20], harness.Published);
    }

    [Fact]
    public void Result_OfCancelledRun_NotPublished()
    {
        using var harness = new Harness();
        harness.DuringWork = (input, _) =>
        {
            if (input == 1)
            {
                harness.Scheduler.Request(2);
            }
        };

        harness.Scheduler.Request(1);
        harness.Time.Advance(Debounce);

        Assert.Equal([1], harness.Runs);
        Assert.Empty(harness.Published);
    }

    [Fact]
    public void Run_ThatThrowsCancelled_IsNotPublished_AndTheLatestStillRuns()
    {
        using var harness = new Harness();
        harness.DuringWork = (input, token) =>
        {
            if (input == 1)
            {
                harness.Scheduler.Request(2);
                token.ThrowIfCancellationRequested();
            }
        };

        harness.Scheduler.Request(1);
        harness.Time.Advance(Debounce * 2);

        Assert.Equal([1, 2], harness.Runs);
        Assert.Equal([20], harness.Published);
    }

    [Fact]
    public void Debounce_ElapsingDuringRun_WaitsForTheRunThenRunsLatest()
    {
        using var harness = new Harness();
        harness.DuringWork = (input, _) =>
        {
            if (input == 1)
            {
                harness.Scheduler.Request(2);
                harness.Time.Advance(Debounce * 2);
                Assert.Equal([1], harness.Runs);
            }
        };

        harness.Scheduler.Request(1);
        harness.Time.Advance(Debounce);

        Assert.Equal([1, 2], harness.Runs);
        Assert.Equal(1, harness.MaxInFlight);
        Assert.Equal([20], harness.Published);
    }

    [Fact]
    public void Dispose_StopsPendingRun()
    {
        var harness = new Harness();

        harness.Scheduler.Request(1);
        harness.Dispose();
        harness.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Empty(harness.Runs);
        Assert.Empty(harness.Published);
    }

    [Fact]
    public void Dispose_DuringRun_CancelsIt_AndDropsItsResult()
    {
        var harness = new Harness();
        var cancelledDuringRun = false;
        harness.DuringWork = (_, token) =>
        {
            harness.Dispose();
            cancelledDuringRun = token.IsCancellationRequested;
        };

        harness.Scheduler.Request(1);
        harness.Time.Advance(Debounce);

        Assert.True(cancelledDuringRun);
        Assert.Empty(harness.Published);
    }

    [Fact]
    public void Request_AfterDispose_IsIgnored()
    {
        var harness = new Harness();
        harness.Dispose();

        harness.Scheduler.Request(1);
        harness.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Empty(harness.Runs);
    }

    [Fact]
    public void Request_AfterWorkThrows_StillRuns()
    {
        using var harness = new Harness();
        harness.DuringWork = (input, _) =>
        {
            if (input == 1)
            {
                throw new InvalidOperationException("decode failed");
            }
        };

        harness.Scheduler.Request(1);
        harness.Time.Advance(Debounce);
        harness.Scheduler.Request(2);
        harness.Time.Advance(Debounce);

        Assert.Equal([1, 2], harness.Runs);
        Assert.Equal([20], harness.Published);
    }
}
