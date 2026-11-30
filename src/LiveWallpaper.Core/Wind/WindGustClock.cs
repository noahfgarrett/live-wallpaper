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

    /// <summary>The seconds one flutter cycle takes. It is exempt from whole-cycles-per-period quantization: the CPU wraps its phase in double.</summary>
    public const double FlutterSeconds = 1.7;

    /// <summary>Whole cycles per period: WindModel's 0.071, 0.113 and 0.029 Hz, rounded (255.6, 406.8, 104.4).</summary>
    public static readonly IReadOnlyList<int> CyclesPerPeriod = [256, 407, 104];

    /// <summary>The fastest of the three sines, in cycles per second.</summary>
    public const double MaxCyclesPerSecond = 407 / PeriodSeconds;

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

    /// <summary>The flutter phase in [0, 1), one cycle per <see cref="FlutterSeconds"/>.</summary>
    public double FlutterPhase { get; private set; }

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
        FlutterPhase = Wrap(FlutterPhase + (dt / FlutterSeconds));
        UpdatePhases();
        return Gust(Phase0, Phase1, Phase2, SnowModel.ClampPct(gustsPct) / 100);
    }

    private void UpdatePhases()
    {
        Phase0 = Wrap((CyclesPerPeriod[0] * _period) + _seedPhases[0]);
        Phase1 = Wrap((CyclesPerPeriod[1] * _period) + _seedPhases[1]);
        Phase2 = Wrap((CyclesPerPeriod[2] * _period) + _seedPhases[2]);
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
