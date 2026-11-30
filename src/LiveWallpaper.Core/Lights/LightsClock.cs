using LiveWallpaper.Core.Snow;

namespace LiveWallpaper.Core.Lights;

/// <summary>
/// The twinkle clock and the time phase, both kept in double as a fraction of <see cref="PeriodSeconds"/>.
/// The How-often rate is integrated here (the twinkle phase advances by dt × rate), and every bulb's cycle count
/// comes from the fixed <see cref="BasePeriodSeconds"/>, so moving the slider changes speed and never jumps a phase.
/// </summary>
public sealed class LightsClock
{
    /// <summary>The period both clocks wrap at, in seconds.</summary>
    public const double PeriodSeconds = 3600;

    /// <summary>The twinkle period at rate 1, before the per-bulb 0.6 to 1.4 factor. The shader quantizes against this, never against the slider.</summary>
    public const double BasePeriodSeconds = 9;

    /// <summary>The twinkle period at How often 100, before the per-bulb factor.</summary>
    public const double FastestPeriodSeconds = 0.9;

    /// <summary>The largest twinkle rate: <see cref="BasePeriodSeconds"/> / <see cref="FastestPeriodSeconds"/>.</summary>
    public const double MaxRate = BasePeriodSeconds / FastestPeriodSeconds;

    /// <summary>The twinkle clock in [0, 1): elapsed time scaled by the rate, as a fraction of <see cref="PeriodSeconds"/>.</summary>
    public double TwinklePhase { get; private set; }

    /// <summary>The unscaled time phase in [0, 1): elapsed seconds as a fraction of <see cref="PeriodSeconds"/>. Shimmer uses it.</summary>
    public double TimePhase { get; private set; }

    /// <summary>The twinkle speed, 1 to 10, at a How-often percentage: <c>9 / lerp(9, 0.9, howOften / 100)</c>.</summary>
    public static double Rate(double howOftenPct)
    {
        var t = SnowModel.ClampPct(howOftenPct) / 100;
        var period = BasePeriodSeconds + ((FastestPeriodSeconds - BasePeriodSeconds) * t);
        return BasePeriodSeconds / period;
    }

    /// <summary>Advances both clocks.</summary>
    /// <returns>The time phase in [0, 1).</returns>
    public double Step(double dtSec, double howOftenPct)
    {
        var dt = double.IsFinite(dtSec) ? Math.Max(0, dtSec) : 0;
        TimePhase = Wrap(TimePhase + (dt / PeriodSeconds));
        TwinklePhase = Wrap(TwinklePhase + (dt * Rate(howOftenPct) / PeriodSeconds));
        return TimePhase;
    }

    private static double Wrap(double value)
    {
        var f = value - Math.Floor(value);
        return f >= 1 ? 0 : f;
    }
}
