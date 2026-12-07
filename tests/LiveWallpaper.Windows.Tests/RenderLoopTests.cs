using System.Diagnostics;

namespace LiveWallpaper.Windows.Tests;

/// <summary>
/// Render-loop timing tests run with no other test in parallel: the WARP rendering tests keep every core busy, which
/// delays the loop's timer and measures the machine's load instead of the loop.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RenderLoopTimingCollection
{
    public const string Name = "Render loop timing";
}

[Collection(RenderLoopTimingCollection.Name)]
public sealed class RenderLoopTests
{
    [Fact]
    public void RenderLoop_CallsFrameAtRequestedInterval()
    {
        WindowsOnly.Require();
        using var loop = new RenderLoop();
        var frames = 0;
        var watch = Stopwatch.StartNew();

        loop.Run(() =>
        {
            frames++;
            if (watch.Elapsed >= TimeSpan.FromSeconds(1))
            {
                loop.Stop();
            }
            return TimeSpan.FromMilliseconds(33);
        });

        Assert.InRange(frames, 21, 39);
    }

    [Fact]
    public void RenderLoop_WithAFrameSchedule_HoldsSixtyFramesASecond()
    {
        WindowsOnly.Require();
        using var loop = new RenderLoop();
        var schedule = new LiveWallpaper.Core.Rendering.FrameSchedule();
        var interval = TimeSpan.FromSeconds(1.0 / 60);
        var frames = 0;
        var watch = Stopwatch.StartNew();

        loop.Run(() =>
        {
            frames++;
            if (watch.Elapsed >= TimeSpan.FromSeconds(1))
            {
                loop.Stop();
            }
            // A few milliseconds of drawing must not lower the rate.
            Thread.SpinWait(20_000);
            return schedule.Next(watch.Elapsed.TotalSeconds, interval);
        });

        // A timer that only ticks every 15.6 ms would manage about 32.
        Assert.InRange(frames, 50, 63);
    }

    [Fact]
    public async Task RenderLoop_IdlesWhenFrameReturnsNullUntilRequested()
    {
        WindowsOnly.Require();
        using var loop = new RenderLoop();
        var frames = 0;
        var helper = Task.Run(async () =>
        {
            await Task.Delay(300);
            loop.RequestFrame();
            await Task.Delay(300);
            loop.Stop();
        }, TestContext.Current.CancellationToken);

        loop.Run(() =>
        {
            frames++;
            return null;
        });
        await helper;

        Assert.Equal(2, frames);
    }

    [Fact]
    public void RenderLoop_StopFromAnotherThreadEndsRun()
    {
        WindowsOnly.Require();
        using var loop = new RenderLoop();
        // A dedicated thread: the thread pool is saturated by the GPU tests on CI.
        var stopper = new Thread(() =>
        {
            Thread.Sleep(200);
            loop.Stop();
        })
        {
            IsBackground = true,
        };
        stopper.Start();

        var watch = Stopwatch.StartNew();
        loop.Run(() => null);
        var elapsed = watch.Elapsed;
        stopper.Join();

        Assert.True(elapsed < TimeSpan.FromSeconds(5));
    }
}
