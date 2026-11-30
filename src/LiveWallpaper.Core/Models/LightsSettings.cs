namespace LiveWallpaper.Core.Models;

public sealed record LightsSettings(
    bool Enabled = false,
    double HowOftenPct = 40,
    double IntensityPct = 60,
    double SensitivityPct = 50)
{
    public bool IsValid => InRange(HowOftenPct) && InRange(IntensityPct) && InRange(SensitivityPct);

    private static bool InRange(double pct) => double.IsFinite(pct) && pct is >= 0 and <= 100;
}
