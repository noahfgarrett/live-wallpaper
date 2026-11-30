namespace LiveWallpaper.Core.Sparkle;

/// <summary>The sparkle time phase: elapsed seconds as a fraction of <see cref="PeriodSeconds"/>, kept in double.</summary>
public sealed class SparkleClock
{
    /// <summary>The period the clock wraps at, in seconds.</summary>
    public const double PeriodSeconds = 3600;

    /// <summary>The time phase in [0, 1).</summary>
    public double TimePhase { get; private set; }

    /// <summary>Advances the clock.</summary>
    /// <returns>The time phase in [0, 1).</returns>
    public double Step(double dtSec)
    {
        var dt = double.IsFinite(dtSec) ? Math.Max(0, dtSec) : 0;
        var sum = TimePhase + (dt / PeriodSeconds);
        var f = sum - Math.Floor(sum);
        TimePhase = f >= 1 ? 0 : f;
        return TimePhase;
    }
}
