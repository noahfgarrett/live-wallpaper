namespace LiveWallpaper.Core.Models;

public sealed record SparkleSettings(
    bool Enabled = false,
    double AmountPct = 40,
    double BrightnessPct = 60)
{
    public bool IsValid => InRange(AmountPct) && InRange(BrightnessPct);

    private static bool InRange(double pct) => double.IsFinite(pct) && pct is >= 0 and <= 100;
}
