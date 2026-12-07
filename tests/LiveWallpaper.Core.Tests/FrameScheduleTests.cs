using LiveWallpaper.Core.Rendering;

namespace LiveWallpaper.Core.Tests;

public sealed class FrameScheduleTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(10);

    [Fact]
    public void FirstFrame_IsDueOneIntervalLater()
    {
        var schedule = new FrameSchedule();

        Assert.Equal(10, schedule.Next(5.0, Interval).TotalMilliseconds, 3);
    }

    [Fact]
    public void Next_CountsFromTheDueTimeNotFromWhenTheFrameFinished()
    {
        var schedule = new FrameSchedule();
        schedule.Next(0, Interval);

        // The frame due at 10 ms took 3 ms; the next one is still due at 20 ms.
        Assert.Equal(7, schedule.Next(0.013, Interval).TotalMilliseconds, 3);
    }

    [Fact]
    public void FallingBehind_DrawsRightAwayWithoutABurstOfCatchUpFrames()
    {
        var schedule = new FrameSchedule();
        schedule.Next(0, Interval);

        Assert.Equal(TimeSpan.Zero, schedule.Next(0.035, Interval));
        Assert.Equal(10, schedule.Next(0.035, Interval).TotalMilliseconds, 3);
    }

    [Fact]
    public void AnExtraFrameBeforeTheDueTime_KeepsTheGrid()
    {
        var schedule = new FrameSchedule();
        schedule.Next(0, Interval);

        // A frame drawn at 3 ms for a settings change finishes at 4 ms; the frame due at 10 ms still comes at 10 ms.
        Assert.Equal(6, schedule.Next(0.004, Interval).TotalMilliseconds, 3);
        Assert.Equal(8, schedule.Next(0.012, Interval).TotalMilliseconds, 3);
    }

    [Fact]
    public void ManyExtraFrames_NeverPushTheGridAheadOfTheClock()
    {
        var schedule = new FrameSchedule();
        var now = 0.0;
        var delay = schedule.Next(now, Interval);
        for (var i = 0; i < 300; i++)
        {
            // An extra frame between every scheduled one, as while a slider is dragged.
            schedule.Next(now + delay.TotalSeconds / 2, Interval);
            now += delay.TotalSeconds;
            delay = schedule.Next(now, Interval);
        }

        Assert.InRange(schedule.Due!.Value - now, 0, Interval.TotalSeconds + 1e-6);
    }

    [Fact]
    public void Reset_StartsAFreshGrid()
    {
        var schedule = new FrameSchedule();
        schedule.Next(0, Interval);
        schedule.Reset();

        Assert.Null(schedule.Due);
        Assert.Equal(10, schedule.Next(7.0, Interval).TotalMilliseconds, 3);
    }

    [Fact]
    public void Lateness_IsHowLongAfterItsDueTimeAFrameStarted()
    {
        var schedule = new FrameSchedule();
        schedule.Next(0, Interval);

        Assert.Equal(2, schedule.LatenessMs(0.012), 6);
        Assert.Equal(0, schedule.LatenessMs(0.008), 6);
    }

    [Fact]
    public void Lateness_IsZeroWithNoFrameDue()
    {
        Assert.Equal(0, new FrameSchedule().LatenessMs(3.0), 6);
    }

    [Fact]
    public void IsEarly_OnlyWhenWokenWellBeforeTheDueTime()
    {
        var schedule = new FrameSchedule();
        schedule.Next(0, Interval);

        Assert.True(schedule.IsEarly(0.004));
        Assert.False(schedule.IsEarly(0.0095));
        Assert.False(schedule.IsEarly(0.011));
        Assert.False(new FrameSchedule().IsEarly(0));
    }

    [Fact]
    public void SixtyFps_WithFourMillisecondFrames_DrawsSixtyFramesASecond()
    {
        var schedule = new FrameSchedule();
        var interval = TimeSpan.FromSeconds(1.0 / 60);
        var now = 0.0;
        var frames = 0;
        var delay = schedule.Next(now, interval);
        while (true)
        {
            now += delay.TotalSeconds;
            if (now >= 2.0)
            {
                break;
            }
            frames++;
            now += 0.004;
            delay = schedule.Next(now, interval);
        }

        Assert.InRange(frames, 119, 120);
    }
}
