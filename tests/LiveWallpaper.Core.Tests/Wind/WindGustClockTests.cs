using System.Drawing;
using System.Numerics;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Wind;

namespace LiveWallpaper.Core.Tests.Wind;

public sealed class WindGustClockTests
{
    private const double Dt = 1.0 / 60;

    // The tuned gust sines (0.11, 0.23 and 0.047 Hz) as whole cycles per 3600 s, the 1.2 s flutter cycle (3000 per
    // 3600 s) and the 0.6 Hz rock (2160 per 3600 s). Literal on purpose: the closed forms below check the clock against
    // these values, not against its own constants.
    private static readonly int[] s_expectedCycles = [396, 828, 169];
    private const int ExpectedFlutterCycles = 3000;
    private const int ExpectedRockCycles = 2160;

    private static bool IsUnit(double v) => double.IsFinite(v) && v is >= 0 and <= 1;

    private static void AssertAllBounded(WindGustClock clock, double g)
    {
        // Checked without building a message per call: this runs millions of times.
        if (!IsUnit(g) || !(clock.Phase0 is >= 0 and < 1) || !(clock.Phase1 is >= 0 and < 1)
            || !(clock.Phase2 is >= 0 and < 1) || !(clock.FlutterPhase is >= 0 and < 1) || !(clock.RockPhase is >= 0 and < 1))
        {
            Assert.Fail($"out of range: g={g} p0={clock.Phase0} p1={clock.Phase1} p2={clock.Phase2} flutter={clock.FlutterPhase} rock={clock.RockPhase}");
        }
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
        var seeds = new[] { clock.Phase0, clock.Phase1, clock.Phase2 };

        // One-second steps for 30 days; the phases are checked against a closed form of the total elapsed time.
        const int Steps = 30 * 24 * 3600;
        for (var i = 1; i <= Steps; i++)
        {
            AssertAllBounded(clock, clock.Step(1, gustsPct));
        }

        AssertMatchesClosedForm(clock, seeds, Steps);
    }

    [Fact]
    public void GustClock_FrameSizedSteps_MatchClosedForm()
    {
        var clock = new WindGustClock(777);
        var seeds = new[] { clock.Phase0, clock.Phase1, clock.Phase2 };

        const int Steps = 600000;
        for (var i = 0; i < Steps; i++)
        {
            clock.Step(Dt, 70);
        }

        AssertMatchesClosedForm(clock, seeds, Steps * Dt);
    }

    [Fact]
    public void GustClock_NonIntegerSteps_MatchClosedForm_After30Days()
    {
        var clock = new WindGustClock(2024);
        var seeds = new[] { clock.Phase0, clock.Phase1, clock.Phase2 };

        // 0.3727 s steps for just under 30 days: the elapsed time is not a whole number of flutter or rock cycles, so
        // the closed forms are not trivially 0.
        const double Step = 0.3727;
        const int Steps = 6954007;
        for (var i = 0; i < Steps; i++)
        {
            AssertAllBounded(clock, clock.Step(Step, 50));
        }

        var elapsed = Steps * Step;
        var period = (elapsed / WindGustClock.PeriodSeconds) % 1;
        Assert.True(CircularDistance((ExpectedRockCycles * period) % 1, 0) > 0.01, "the rock oracle is trivially 0");
        Assert.True(CircularDistance((ExpectedFlutterCycles * period) % 1, 0) > 0.01, "the flutter oracle is trivially 0");
        AssertMatchesClosedForm(clock, seeds, elapsed);
    }

    private static void AssertMatchesClosedForm(WindGustClock clock, double[] seeds, double elapsedSec)
    {
        var period = (elapsedSec / WindGustClock.PeriodSeconds) % 1;
        double[] actual = [clock.Phase0, clock.Phase1, clock.Phase2];
        for (var i = 0; i < 3; i++)
        {
            var expected = ((s_expectedCycles[i] * period) + seeds[i]) % 1;
            Assert.True(CircularDistance(expected, actual[i]) < 1e-5, $"phase {i}: expected {expected}, actual {actual[i]}");
        }
        var flutter = (ExpectedFlutterCycles * period) % 1;
        Assert.True(CircularDistance(flutter, clock.FlutterPhase) < 1e-5, $"flutter: expected {flutter}, actual {clock.FlutterPhase}");
        var rock = (ExpectedRockCycles * period) % 1;
        Assert.True(CircularDistance(rock, clock.RockPhase) < 1e-5, $"rock: expected {rock}, actual {clock.RockPhase}");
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
        var swept = new WindGustClock(99);
        var steady = new WindGustClock(99);
        var differed = false;

        for (var i = 0; i < 5000; i++)
        {
            var gusts = i < 1000 ? 0 : (i * 37 % 101);
            var gSwept = swept.Step(Dt, gusts);
            var gSteady = steady.Step(Dt, 50);

            Assert.Equal(steady.Phase0, swept.Phase0);
            Assert.Equal(steady.Phase1, swept.Phase1);
            Assert.Equal(steady.Phase2, swept.Phase2);
            Assert.Equal(steady.FlutterPhase, swept.FlutterPhase);
            Assert.Equal(steady.RockPhase, swept.RockPhase);
            differed |= gSwept != gSteady;
        }

        Assert.True(differed, "only g should change with the slider");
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

        for (var i = 0; i < 30 * 24 * 3600; i++)
        {
            clock.Step(1, settings.GustsPct);
            WindFrameBuilder.Build(clock, settings, new RectangleF(0, 0, 3840, 2160), 2160, new Size(3840, 2160), new Size(960, 540), Vector2.UnitX, 0, ref constants);
        }

        // (float)phase can round up to exactly 1; the shader fracs the phases.
        Assert.True(constants.Phase0 is >= 0 and <= 1);
        Assert.True(constants.Phase1 is >= 0 and <= 1);
        Assert.True(constants.Phase2 is >= 0 and <= 1);
        Assert.True(constants.FlutterPhase is >= 0 and <= 1);
        Assert.True(constants.RockPhase is >= 0 and <= 1);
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
        WindFrameBuilder.Build(clock, new WindSettings(true, 50, 10, 50), bounds, bounds.Height, size, new Size(480, 270), Vector2.UnitX, 0, ref constants);
        var before = (constants.Phase0, constants.RockPhase);

        clock.Step(Dt, 90);
        WindFrameBuilder.Build(clock, new WindSettings(true, 100, 90, 0), bounds, bounds.Height, size, new Size(480, 270), Vector2.UnitX, 0, ref constants);

        Assert.True(CircularDistance(before.Phase0, constants.Phase0) < 2 * Dt * 828 / 3600.0);
        Assert.True(CircularDistance(before.RockPhase, constants.RockPhase) < 2 * Dt * 2160 / 3600.0);
    }

    [Theory]
    [InlineData(1080, 0, 1)]
    [InlineData(1080, 23.328, 1)]
    [InlineData(1080, 10, 1)]
    [InlineData(1080, 46.656, 0.5)]
    [InlineData(2000, 86.4, 0.5)]
    public void FrameBuilder_RockSlope_SlowsTheRockOnlyPastTheDefaultArrowsPeak(double displayedImageHeight, double maxPeakPx, float expected)
    {
        var constants = new WindFrameConstants();
        var bounds = new RectangleF(0, 0, 1920, 1080);

        // The default arrow's peak is 0.12 × 0.18 × the displayed image height (23.328 px at 1080).
        WindFrameBuilder.Build(new WindGustClock(1), new WindSettings(true, 0, 0, 0), bounds, displayedImageHeight, new Size(1920, 1080), new Size(480, 270), Vector2.UnitX, maxPeakPx, ref constants);

        Assert.Equal(expected, constants.RockSlope, 4);
    }

    [Fact]
    public void FrameBuilder_RockSlope_IgnoresTheSliders()
    {
        var constants = new WindFrameConstants();
        var bounds = new RectangleF(0, 0, 1920, 1080);

        WindFrameBuilder.Build(new WindGustClock(1), new WindSettings(true, 0, 0, 0), bounds, 1080, new Size(1920, 1080), new Size(480, 270), Vector2.UnitX, 70, ref constants);
        var calm = constants.RockSlope;
        WindFrameBuilder.Build(new WindGustClock(1), new WindSettings(true, 100, 100, 100), bounds, 1080, new Size(1920, 1080), new Size(480, 270), Vector2.UnitX, 70, ref constants);

        Assert.Equal(calm, constants.RockSlope);
    }

    [Fact]
    public void FrameBuilder_Travel_IsTheFieldsTravel()
    {
        var constants = new WindFrameConstants();
        var travel = Vector2.Normalize(new Vector2(-3, 1));

        WindFrameBuilder.Build(new WindGustClock(1), new WindSettings(), new RectangleF(0, 0, 1920, 1080), 1080, new Size(1920, 1080), new Size(480, 270), travel, 0, ref constants);

        Assert.Equal(travel, constants.Travel);
    }

    [Fact]
    public void FrameBuilder_RockPhase_IsTheClocks()
    {
        var clock = new WindGustClock(3);
        var constants = new WindFrameConstants();
        clock.Step(123.456, 50);

        WindFrameBuilder.Build(clock, new WindSettings(), new RectangleF(0, 0, 1920, 1080), 1080, new Size(1920, 1080), new Size(480, 270), Vector2.UnitX, 0, ref constants);

        Assert.Equal((float)clock.RockPhase, constants.RockPhase);
    }

    [Fact]
    public void FrameBuilder_RockConstants_AreTheTunedValues()
    {
        var constants = new WindFrameConstants();

        WindFrameBuilder.Build(new WindGustClock(1), new WindSettings(), new RectangleF(0, 0, 1920, 1080), 1080, new Size(1920, 1080), new Size(480, 270), Vector2.UnitX, 0, ref constants);

        // 2160 whole cycles per 3600 s is 0.6 Hz.
        Assert.Equal((0.6f, 0.55f, 120f, 0.35f), (constants.RockHz, constants.RockAmp, constants.BranchCell, constants.BranchSpread));
    }

    [Theory]
    [InlineData(1080, 300)]
    [InlineData(2160, 600)]
    [InlineData(540, 150)]
    public void FrameBuilder_WaveSpeed_Is300PxPerSecondPer1080PxOfImage(float imageHeight, float expectedPxPerSec)
    {
        var constants = new WindFrameConstants();

        WindFrameBuilder.Build(new WindGustClock(1), new WindSettings(), new RectangleF(0, 0, 1920, 1080), imageHeight, new Size(1920, 1080), new Size(480, 270), Vector2.UnitX, 0, ref constants);

        Assert.Equal(expectedPxPerSec, constants.WaveSpeed, 3);
    }

    [Fact]
    public void FrameBuilder_ImageDest_IsTheDecodedCropsDestination()
    {
        var constants = new WindFrameConstants();

        WindFrameBuilder.Build(new WindGustClock(1), new WindSettings(), new RectangleF(10, 20, 1900, 1040), 2000, new Size(1920, 1080), new Size(480, 270), Vector2.UnitX, 0, ref constants);

        Assert.Equal(new Vector4(10, 20, 1900, 1040), constants.ImageDest);
    }

    [Fact]
    public void FrameConstants_AreSixteenByteAligned()
    {
        Assert.Equal(0, System.Runtime.InteropServices.Marshal.SizeOf<WindFrameConstants>() % 16);
    }

    [Theory]
    [InlineData(nameof(WindFrameConstants.ImageDest), 0)]
    [InlineData(nameof(WindFrameConstants.Resolution), 16)]
    [InlineData(nameof(WindFrameConstants.Phase0), 24)]
    [InlineData(nameof(WindFrameConstants.Phase1), 28)]
    [InlineData(nameof(WindFrameConstants.Phase2), 32)]
    [InlineData(nameof(WindFrameConstants.FlutterPhase), 36)]
    [InlineData(nameof(WindFrameConstants.Gusts), 40)]
    [InlineData(nameof(WindFrameConstants.Sway), 44)]
    [InlineData(nameof(WindFrameConstants.Flutter), 48)]
    [InlineData(nameof(WindFrameConstants.Scale), 52)]
    [InlineData(nameof(WindFrameConstants.WaveSpeed), 56)]
    [InlineData(nameof(WindFrameConstants.RockPhase), 60)]
    [InlineData(nameof(WindFrameConstants.FieldUvPerPx), 64)]
    [InlineData(nameof(WindFrameConstants.RockHz), 72)]
    [InlineData(nameof(WindFrameConstants.RockAmp), 76)]
    [InlineData(nameof(WindFrameConstants.BranchCell), 80)]
    [InlineData(nameof(WindFrameConstants.BranchSpread), 84)]
    [InlineData(nameof(WindFrameConstants.Travel), 88)]
    [InlineData(nameof(WindFrameConstants.RockSlope), 96)]
    public void FrameConstants_FieldOffsets_MatchTheShader(string field, int offset)
    {
        // WindMotion.hlsli's cbuffer WindFrame lists the same byte offsets; HLSL packing never lets a field straddle 16 bytes.
        Assert.Equal(offset, (int)System.Runtime.InteropServices.Marshal.OffsetOf<WindFrameConstants>(field));
    }

    [Fact]
    public void FrameConstants_Are112Bytes()
    {
        Assert.Equal(112, System.Runtime.InteropServices.Marshal.SizeOf<WindFrameConstants>());
    }
}
