using System.Drawing;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Wind;

namespace LiveWallpaper.Core.Tests.Wind;

public sealed class WindGustClockTests
{
    private const double Dt = 1.0 / 60;
    private const double ThirtyDays = 30 * 24 * 3600.0;

    private static bool IsUnit(double v) => double.IsFinite(v) && v is >= 0 and <= 1;

    private static void AssertAllBounded(WindGustClock clock, double g)
    {
        Assert.True(IsUnit(g), $"g={g}");
        Assert.True(clock.Phase0 is >= 0 and < 1, $"Phase0={clock.Phase0}");
        Assert.True(clock.Phase1 is >= 0 and < 1, $"Phase1={clock.Phase1}");
        Assert.True(clock.Phase2 is >= 0 and < 1, $"Phase2={clock.Phase2}");
        Assert.True(clock.FlutterPhase is >= 0 and < 1, $"FlutterPhase={clock.FlutterPhase}");
    }

    private static double CircularDistance(double a, double b)
    {
        var d = Math.Abs(a - b);
        return Math.Min(d, 1 - d);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    [InlineData(100)]
    public void GustClock_StaysInUnitRange_After30Days(double gustsPct)
    {
        var clock = new WindGustClock(12345);

        // A single 30-day step, then real-time frames: stepping every frame for 30 days is 155 million calls.
        AssertAllBounded(clock, clock.Step(ThirtyDays, gustsPct));
        for (var i = 0; i < 3600; i++)
        {
            AssertAllBounded(clock, clock.Step(Dt, gustsPct));
        }
    }

    [Fact]
    public void GustClock_ZeroGusts_IsSteady()
    {
        var clock = new WindGustClock(7);

        for (var i = 0; i < 1000; i++)
        {
            Assert.Equal(0.5, clock.Step(0.37, 0));
        }
    }

    [Fact]
    public void GustClock_FullGusts_SwingsBothWays()
    {
        var clock = new WindGustClock(7);
        double min = 1, max = 0;
        for (var i = 0; i < 20000; i++)
        {
            var g = clock.Step(0.5, 100);
            min = Math.Min(min, g);
            max = Math.Max(max, g);
        }

        Assert.True(min < 0.25, $"min={min}");
        Assert.True(max > 0.75, $"max={max}");
    }

    [Fact]
    public void GustClock_SliderChange_DoesNotJumpPhase()
    {
        var clock = new WindGustClock(99);
        for (var i = 0; i < 500; i++)
        {
            clock.Step(Dt, 0);
        }
        var before = (clock.Phase0, clock.Phase1, clock.Phase2, clock.FlutterPhase);

        clock.Step(Dt, 100);

        var limit = 2 * Dt * WindGustClock.MaxCyclesPerSecond;
        Assert.True(CircularDistance(before.Phase0, clock.Phase0) < limit);
        Assert.True(CircularDistance(before.Phase1, clock.Phase1) < limit);
        Assert.True(CircularDistance(before.Phase2, clock.Phase2) < limit);
        Assert.True(CircularDistance(before.FlutterPhase, clock.FlutterPhase) < 2 * Dt / WindGustClock.FlutterSeconds);
    }

    [Fact]
    public void GustClock_SameSeed_SameSequence()
    {
        var a = new WindGustClock(5);
        var b = new WindGustClock(5);

        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(a.Step(Dt, 60), b.Step(Dt, 60));
        }
    }

    [Fact]
    public void GustClock_NonFiniteInputs_DoNotPoison()
    {
        var clock = new WindGustClock(1);
        clock.Step(double.NaN, double.NaN);
        clock.Step(double.PositiveInfinity, 50);

        AssertAllBounded(clock, clock.Step(Dt, 50));
    }

    [Fact]
    public void FrameBuilder_ValuesBounded_After30Days()
    {
        var clock = new WindGustClock(42);
        var settings = new WindSettings(true, 100, 100, 100);
        var constants = new WindFrameConstants();

        clock.Step(ThirtyDays, settings.GustsPct);
        for (var i = 0; i < 600; i++)
        {
            clock.Step(Dt, settings.GustsPct);
            WindFrameBuilder.Build(clock, settings, new RectangleF(0, 0, 3840, 2160), new Size(3840, 2160), new Size(960, 540), ref constants);
        }

        Assert.True(constants.Phase0 is >= 0 and < 1);
        Assert.True(constants.Phase1 is >= 0 and < 1);
        Assert.True(constants.Phase2 is >= 0 and < 1);
        Assert.True(constants.FlutterPhase is >= 0 and < 1);
        Assert.True(constants.Gusts is >= 0 and <= 1);
        Assert.True(constants.Sway is >= 0 and <= 1);
        Assert.True(constants.Flutter is >= 0 and <= 1);
        Assert.Equal(3840f, constants.Resolution.X);
        Assert.Equal(1f / (WindField.Downscale * 960f), constants.FieldUvPerPx.X, 9);
    }

    [Fact]
    public void FrameBuilder_SliderChange_DoesNotJumpPhases()
    {
        var clock = new WindGustClock(42);
        var constants = new WindFrameConstants();
        var bounds = new RectangleF(0, 0, 1920, 1080);
        var size = new Size(1920, 1080);
        clock.Step(1000, 10);
        WindFrameBuilder.Build(clock, new WindSettings(true, 50, 10, 50), bounds, size, new Size(480, 270), ref constants);
        var before = constants.Phase0;

        clock.Step(Dt, 90);
        WindFrameBuilder.Build(clock, new WindSettings(true, 50, 90, 50), bounds, size, new Size(480, 270), ref constants);

        Assert.True(CircularDistance(before, constants.Phase0) < 2 * Dt * WindGustClock.MaxCyclesPerSecond);
    }

    [Fact]
    public void FrameConstants_AreSixteenByteAligned()
    {
        Assert.Equal(0, System.Runtime.InteropServices.Marshal.SizeOf<WindFrameConstants>() % 16);
    }
}
