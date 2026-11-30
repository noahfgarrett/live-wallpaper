using System.Drawing;
using System.Runtime.InteropServices;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Sparkle;

namespace LiveWallpaper.Core.Tests.Sparkle;

public sealed class SparkleFrameBuilderTests
{
    private const double Dt = 1.0 / 60;
    private const double LongDt = 1.7;
    private const int LongSteps = 1524000;

    private static double CircularDistance(double a, double b)
    {
        var d = Math.Abs(a - b);
        return Math.Min(d, 1 - d);
    }

    [Fact]
    public void SparkleClock_StaysInUnitRange_After30Days()
    {
        var clock = new SparkleClock();
        // 30 days at dt = 1.7 s: 2,590,800 s is 719.666... periods, so the closed form is clearly non-zero.
        for (var i = 1; i <= LongSteps; i++)
        {
            var phase = clock.Step(LongDt);
            if (!(phase is >= 0 and < 1))
            {
                Assert.Fail($"out of range at step {i}: {phase}");
            }
        }

        var expected = LongSteps * LongDt / SparkleClock.PeriodSeconds % 1;
        Assert.True(expected > 0.1, "the oracle should not be near zero");
        Assert.True(CircularDistance(expected, clock.TimePhase) < 1e-9, $"expected {expected}, actual {clock.TimePhase}");
    }

    [Fact]
    public void SparkleClock_FrameSizedSteps_MatchClosedForm()
    {
        var clock = new SparkleClock();
        const int Steps = 600000;
        for (var i = 0; i < Steps; i++)
        {
            clock.Step(Dt);
        }

        Assert.True(CircularDistance(Steps * Dt / SparkleClock.PeriodSeconds % 1, clock.TimePhase) < 1e-9);
    }

    [Fact]
    public void SparkleClock_NonFiniteInputs_DoNotPoison()
    {
        var clock = new SparkleClock();
        clock.Step(double.NaN);
        clock.Step(double.NegativeInfinity);
        clock.Step(Dt);

        Assert.True(clock.TimePhase is >= 0 and < 1);
    }

    [Fact]
    public void SparkleFrame_ValuesBounded_After30Days()
    {
        var clock = new SparkleClock();
        var settings = new SparkleSettings(true, 100, 100);
        var constants = new SparkleFrameConstants();

        for (var i = 1; i <= LongSteps; i++)
        {
            clock.Step(LongDt);
            SparkleFrameBuilder.Build(clock.TimePhase, settings, new RectangleF(0, 0, 3840, 2160), new Size(3840, 2160), true, ref constants);
            // (float)phase can round up to exactly 1; the shader fracs the phase.
            if (!(constants.TimePhase is >= 0 and <= 1))
            {
                Assert.Fail($"out of range at step {i}: {constants.TimePhase}");
            }
        }

        Assert.Equal(LongSteps * LongDt / SparkleClock.PeriodSeconds % 1, constants.TimePhase, 1e-6);
        Assert.Equal(1f, constants.Amount);
        Assert.Equal(1.2f, constants.Intensity);
        Assert.Equal(2f, constants.Scale);
    }

    [Fact]
    public void SparkleFrame_SettingsChange_DoesNotMoveTimePhase()
    {
        var constants = new SparkleFrameConstants();
        var bounds = new RectangleF(0, 0, 1920, 1080);
        var size = new Size(1920, 1080);
        SparkleFrameBuilder.Build(0.4, new SparkleSettings(true, 10, 10), bounds, size, true, ref constants);
        var before = constants.TimePhase;

        SparkleFrameBuilder.Build(0.4, new SparkleSettings(true, 90, 90), bounds, size, true, ref constants);

        Assert.Equal(before, constants.TimePhase);
    }

    [Fact]
    public void SparkleFrame_NoRegionsFlag_Set()
    {
        var constants = new SparkleFrameConstants();
        var bounds = new RectangleF(0, 0, 100, 100);
        var settings = new SparkleSettings(true, 40, 60);

        SparkleFrameBuilder.Build(0, settings, bounds, new Size(100, 100), false, ref constants);
        Assert.Equal(1u, constants.NoRegions);

        SparkleFrameBuilder.Build(0, settings, bounds, new Size(100, 100), true, ref constants);
        Assert.Equal(0u, constants.NoRegions);
    }

    [Fact]
    public void SparkleFrame_ClampsOutOfRangeSettings()
    {
        var constants = new SparkleFrameConstants();

        SparkleFrameBuilder.Build(0, new SparkleSettings(true, -5, 500), new RectangleF(0, 0, 10, 10), new Size(10, 10), true, ref constants);

        Assert.Equal(0f, constants.Amount);
        Assert.Equal(1.2f, constants.Intensity);
    }

    [Fact]
    public void FrameConstants_AreSixteenByteAligned()
    {
        Assert.Equal(0, Marshal.SizeOf<SparkleFrameConstants>() % 16);
    }
}
