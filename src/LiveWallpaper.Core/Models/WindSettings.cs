namespace LiveWallpaper.Core.Models;

public sealed record WindSettings(
    bool Enabled = false,
    double SwayPct = 50,
    double GustsPct = 50,
    double FlutterPct = 40)
{
    public bool IsValid => InRange(SwayPct) && InRange(GustsPct) && InRange(FlutterPct);

    private static bool InRange(double pct) => double.IsFinite(pct) && pct is >= 0 and <= 100;
}
