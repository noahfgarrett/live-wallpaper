using LiveWallpaper.Core.Snow;

namespace LiveWallpaper.Core.Wind;

/// <summary>
/// A gust value built from three sines like <see cref="WindModel"/>. The clock is kept in double as a fraction of
/// <see cref="PeriodSeconds"/>, and each sine's frequency is a whole number of cycles per period, so every phase is
/// exact after any run time and the shader only ever sees values in [0, 1).
/// </summary>
public sealed class WindGustClock
{
    /// <summary>The period the clock wraps at, in seconds.</summary>
    public const double PeriodSeconds = 3600;

    /// <summary>The seconds one flutter cycle takes: 3000 whole cycles per period.</summary>
    public const double FlutterSeconds = 1.2;

    /// <summary>
    /// Whole rocking cycles per period: 0.6 Hz, the back-and-forth of a tree in the wind. Tuned in the M6 spike (v2, after
    /// "super subtle"): the gust sines alone only lean the tree.
    /// </summary>
    public const int RockCyclesPerPeriod = 2160;

    /// <summary>
    /// Whole cycles per period: 0.11, 0.23 and 0.047 Hz (periods of about 9, 4 and 21 s), rounded (396, 828, 169.2).
    /// Tuned in the M6 spike: WindModel's slower rain-wind sines read as no motion on a tree.
    /// </summary>
    public static readonly IReadOnlyList<int> CyclesPerPeriod = [396, 828, 169];

    /// <summary>The fastest of the three sines, in cycles per second.</summary>
    public const double MaxCyclesPerSecond = 828 / PeriodSeconds;

    /// <summary>PeriodSeconds / FlutterSeconds.</summary>
    private const int FlutterCyclesPerPeriod = 3000;

    private static readonly double[] s_weights = [1, 0.6, 0.4];
    private readonly double[] _seedPhases = new double[3];
    private double _period;

    public WindGustClock(uint seed)
    {
        var state = seed;
        for (var i = 0; i < _seedPhases.Length; i++)
        {
            _seedPhases[i] = Mulberry32(ref state);
        }
        UpdatePhases();
    }

    /// <summary>The phase, in cycles, of each gust sine: <c>frac(cycles * frac(t / PeriodSeconds) + seed)</c>.</summary>
    public double Phase0 { get; private set; }
    public double Phase1 { get; private set; }
    public double Phase2 { get; private set; }

    /// <summary>The flutter phase in [0, 1), one cycle per <see cref="FlutterSeconds"/>: <c>frac(3000 * frac(t / PeriodSeconds))</c>.</summary>
    public double FlutterPhase { get; private set; }

    /// <summary>The rock phase in [0, 1), <see cref="RockCyclesPerPeriod"/> cycles per period: <c>frac(2160 * frac(t / PeriodSeconds))</c>.</summary>
    public double RockPhase { get; private set; }

    /// <summary>
    /// The gust value at a travel delay of zero: 0.5 plus the three-sine swing scaled by <paramref name="gusts"/> in [0, 1].
    /// The shader evaluates the same formula per pixel, with the delay subtracted from each phase.
    /// </summary>
    public static double Gust(double phase0, double phase1, double phase2, double gusts)
    {
        var swing = ((s_weights[0] * Math.Sin(2 * Math.PI * phase0))
            + (s_weights[1] * Math.Sin(2 * Math.PI * phase1))
            + (s_weights[2] * Math.Sin(2 * Math.PI * phase2))) / 2;
        return Math.Clamp(0.5 + (0.5 * gusts * swing), 0, 1);
    }

    /// <summary>Advances the clock; a gusts change alters the swing's size and never any phase.</summary>
    /// <returns>The gust value g in [0, 1]; exactly 0.5 when <paramref name="gustsPct"/> is 0.</returns>
    public double Step(double dtSec, double gustsPct)
    {
        var dt = double.IsFinite(dtSec) ? Math.Max(0, dtSec) : 0;
        _period = Wrap(_period + (dt / PeriodSeconds));
        UpdatePhases();
        return Gust(Phase0, Phase1, Phase2, SnowModel.ClampPct(gustsPct) / 100);
    }

    private void UpdatePhases()
    {
        Phase0 = Wrap((CyclesPerPeriod[0] * _period) + _seedPhases[0]);
        Phase1 = Wrap((CyclesPerPeriod[1] * _period) + _seedPhases[1]);
        Phase2 = Wrap((CyclesPerPeriod[2] * _period) + _seedPhases[2]);
        FlutterPhase = Wrap(FlutterCyclesPerPeriod * _period);
        RockPhase = Wrap(RockCyclesPerPeriod * _period);
    }

    private static double Wrap(double value)
    {
        var f = value - Math.Floor(value);
        return f >= 1 ? 0 : f;
    }

    private static double Mulberry32(ref uint state)
    {
        unchecked
        {
            state += 0x6D2B79F5;
            var t = state;
            t = (t ^ (t >> 15)) * (t | 1);
            t ^= t + ((t ^ (t >> 7)) * (t | 61));
            return (t ^ (t >> 14)) / 4294967296.0;
        }
    }
}
