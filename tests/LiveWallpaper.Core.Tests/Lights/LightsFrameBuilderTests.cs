using System.Drawing;
using System.Runtime.InteropServices;
using LiveWallpaper.Core.Lights;
using LiveWallpaper.Core.Models;

namespace LiveWallpaper.Core.Tests.Lights;

public sealed class LightsFrameBuilderTests
{
    private const double Dt = 1.0 / 60;

    private static double CircularDistance(double a, double b)
    {
        var d = Math.Abs(a - b);
        return Math.Min(d, 1 - d);
    }

    // 30 days at dt = 1.7 s: 1,524,000 steps is 2,590,800 s = 719.666... periods, so every closed-form phase is clearly non-zero.
    private const double LongDt = 1.7;
    private const int LongSteps = 1524000;

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(40, 1.5625)]
    [InlineData(100, 10.0)]
    public void LightsClock_StaysInUnitRange_After30Days(double howOftenPct, double expectedRate)
    {
        var clock = new LightsClock();
        for (var i = 1; i <= LongSteps; i++)
        {
            var time = clock.Step(LongDt, howOftenPct);
            if (!(time is >= 0 and < 1) || !(clock.TwinklePhase is >= 0 and < 1))
            {
                Assert.Fail($"out of range at step {i}: time={time} twinkle={clock.TwinklePhase}");
            }
        }

        var elapsed = LongSteps * LongDt;
        var expectedTime = elapsed / LightsClock.PeriodSeconds % 1;
        var expectedTwinkle = elapsed * expectedRate / LightsClock.PeriodSeconds % 1;
        Assert.True(expectedTime > 0.1 && expectedTwinkle > 0.1, "the oracle should not be near zero");
        Assert.True(CircularDistance(expectedTime, clock.TimePhase) < 1e-9, $"time: expected {expectedTime}, actual {clock.TimePhase}");
        Assert.True(CircularDistance(expectedTwinkle, clock.TwinklePhase) < 1e-9, $"twinkle: expected {expectedTwinkle}, actual {clock.TwinklePhase}");
    }

    [Fact]
    public void LightsClock_FrameSizedSteps_MatchClosedForm()
    {
        var clock = new LightsClock();
        const int Steps = 600000;
        for (var i = 0; i < Steps; i++)
        {
            clock.Step(Dt, 70);
        }

        // Rate(70) = 9 / (9 - 8.1 * 0.7) = 9 / 3.33
        var elapsed = Steps * Dt;
        Assert.True(CircularDistance(elapsed / LightsClock.PeriodSeconds % 1, clock.TimePhase) < 1e-9);
        Assert.True(CircularDistance(elapsed * (9 / 3.33) / LightsClock.PeriodSeconds % 1, clock.TwinklePhase) < 1e-9);
    }

    [Fact]
    public void Rate_RunsFromOneToTen_AlongTheLerpedPeriod()
    {
        Assert.Equal(1, LightsClock.Rate(0), 12);
        Assert.Equal(9 / 6.975, LightsClock.Rate(25), 12);
        Assert.Equal(9 / 4.95, LightsClock.Rate(50), 12);
        Assert.Equal(10, LightsClock.Rate(100), 12);
        Assert.Equal(LightsClock.MaxRate, LightsClock.Rate(100), 12);
    }

    [Fact]
    public void LightsClock_NonFiniteInputs_DoNotPoison()
    {
        var clock = new LightsClock();
        clock.Step(double.NaN, double.NaN);
        clock.Step(double.PositiveInfinity, 50);
        clock.Step(Dt, 50);

        Assert.True(clock.TimePhase is >= 0 and < 1);
        Assert.True(clock.TwinklePhase is >= 0 and < 1);
    }

    [Fact]
    public void HowOftenChange_DoesNotJumpTwinklePhase_AndLeavesTimePhaseIdentical()
    {
        var swept = new LightsClock();
        var steady = new LightsClock();
        var previous = swept.TwinklePhase;
        var sawDifference = false;

        for (var i = 0; i < 20000; i++)
        {
            var howOften = i < 5000 ? 0 : (i * 37 % 101);
            swept.Step(Dt, howOften);
            steady.Step(Dt, 50);

            Assert.Equal(steady.TimePhase, swept.TimePhase);
            var delta = CircularDistance(previous, swept.TwinklePhase);
            Assert.True(delta <= (Dt * LightsClock.MaxRate / LightsClock.PeriodSeconds) + 1e-12, $"jump {delta} at step {i}");
            previous = swept.TwinklePhase;
            sawDifference |= swept.TwinklePhase != steady.TwinklePhase;
        }

        Assert.True(sawDifference, "the slider should alter the twinkle speed");
    }

    [Fact]
    public void LightsFrame_ValuesBounded_After30Days()
    {
        var clock = new LightsClock();
        var settings = new LightsSettings(true, 100, 100, 50);
        var constants = new LightsFrameConstants();

        for (var i = 1; i <= LongSteps; i++)
        {
            clock.Step(LongDt, settings.HowOftenPct);
            LightsFrameBuilder.Build(clock.TwinklePhase, clock.TimePhase, settings, new RectangleF(0, 0, 3840, 2160), new Size(3840, 2160), ref constants);
            // (float)phase can round up to exactly 1; the shader fracs the phases.
            if (!(constants.TwinklePhase is >= 0 and <= 1) || !(constants.TimePhase is >= 0 and <= 1))
            {
                Assert.Fail($"out of range at step {i}: twinkle={constants.TwinklePhase} time={constants.TimePhase}");
            }
        }

        var elapsed = LongSteps * LongDt;
        Assert.Equal(elapsed / LightsClock.PeriodSeconds % 1, constants.TimePhase, 1e-6);
        Assert.Equal(elapsed * 10 / LightsClock.PeriodSeconds % 1, constants.TwinklePhase, 1e-6);
        Assert.Equal(1f, constants.Intensity);
        Assert.Equal(3840f, constants.Resolution.X);
        Assert.Equal(2160f, constants.ImageDest.W);
    }

    [Fact]
    public void LightsFrame_IntensityIsClamped()
    {
        var constants = new LightsFrameConstants();
        LightsFrameBuilder.Build(0.25, 0.5, new LightsSettings(true, 40, 250, 50), new RectangleF(0, 0, 10, 10), new Size(10, 10), ref constants);

        Assert.Equal(1f, constants.Intensity);
        Assert.Equal(0.25f, constants.TwinklePhase);
        Assert.Equal(0.5f, constants.TimePhase);
    }

    [Fact]
    public void WriteInstances_CopiesEveryBulb()
    {
        var list = new LightList([
            new Bulb(0.1f, 0.2f, 0.003f, 1f, 0.5f, 0.25f, 7),
            new Bulb(0.9f, 0.8f, 0.01f, 0.2f, 1f, 0.6f, 4000000000),
        ]);
        var destination = new LightInstance[3];

        LightsFrameBuilder.WriteInstances(list, destination);

        Assert.Equal(0.1f, destination[0].X);
        Assert.Equal(0.2f, destination[0].Y);
        Assert.Equal(0.003f, destination[0].Radius);
        Assert.Equal(7u, destination[0].Seed);
        Assert.Equal(0.25f, destination[0].B);
        Assert.Equal(0.9f, destination[1].X);
        Assert.Equal(4000000000u, destination[1].Seed);
        Assert.Equal(1f, destination[1].G);
        Assert.Equal(default, destination[2]);
    }

    [Fact]
    public void WriteInstances_EmptyList_WritesNothing()
    {
        var destination = new LightInstance[0];

        LightsFrameBuilder.WriteInstances(LightList.Empty, destination);

        Assert.Empty(destination);
    }

    [Fact]
    public void WriteInstances_ThrowsWhenDestinationTooSmall()
    {
        var list = new LightList([new Bulb(0, 0, 0.01f, 1, 1, 1, 1), new Bulb(1, 1, 0.01f, 1, 1, 1, 2)]);

        Assert.Throws<ArgumentException>(() => LightsFrameBuilder.WriteInstances(list, new LightInstance[1]));
    }

    [Theory]
    [InlineData(0, 1f)]
    [InlineData(50, 9f / 4.95f)]
    [InlineData(100, 10f)]
    [InlineData(250, 10f)]
    public void LightsFrame_CarriesTheTwinkleRate(double howOftenPct, float expectedRate)
    {
        var constants = new LightsFrameConstants();

        LightsFrameBuilder.Build(0.25, 0.5, new LightsSettings(true, howOftenPct, 60, 50), new RectangleF(0, 0, 10, 10), new Size(10, 10), ref constants);

        Assert.Equal(expectedRate, constants.Rate, 5);
    }

    [Fact]
    public void LightsFrameConstants_Are48BytesWithRateInTheThirdVector()
    {
        Assert.Equal(48, Marshal.SizeOf<LightsFrameConstants>());
        Assert.Equal(36, (int)Marshal.OffsetOf<LightsFrameConstants>(nameof(LightsFrameConstants.Rate)));
    }

    [Fact]
    public void LightsFrameConstants_WindOnFollowsRate()
    {
        // Lights.hlsl reads windOn at byte 40.
        Assert.Equal(40, (int)Marshal.OffsetOf<LightsFrameConstants>(nameof(LightsFrameConstants.WindOn)));
    }

    [Fact]
    public void Structs_AreSixteenByteAligned()
    {
        Assert.Equal(0, Marshal.SizeOf<LightsFrameConstants>() % 16);
        Assert.Equal(0, Marshal.SizeOf<LightInstance>() % 16);
    }
}
