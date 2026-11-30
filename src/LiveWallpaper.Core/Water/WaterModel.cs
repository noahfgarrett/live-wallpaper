using System.Drawing;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Snow;

namespace LiveWallpaper.Core.Water;

public static class WaterModel
{
    /// <summary>Seconds the water takes to cross one arrow length.</summary>
    public const double ArrowSeconds = 4;

    /// <summary>The longest mist reach, as a fraction of the displayed image height.</summary>
    public const double MaxMistReachFraction = 0.14;

    public static double CycleSeconds(double stretchPct) => 0.5 + (2.5 * SnowModel.ClampPct(stretchPct) / 100);

    public static double MistReachPx(double mistPct, double displayedImageHeightPx) =>
        (0.04 + (0.10 * mistPct / 100)) * displayedImageHeightPx;

    /// <summary>The flow speed in pixels per second, along the arrow's on-screen direction.</summary>
    public static (double X, double Y) SpeedPxPerSec(RegionPoint flow, SizeF displayedImagePx)
    {
        var w = displayedImagePx.Width;
        var h = displayedImagePx.Height;
        var dx = flow.X * w;
        var dy = flow.Y * h;
        var dirLength = Math.Sqrt((dx * dx) + (dy * dy));
        if (dirLength <= 0 || h <= 0)
        {
            return (0, 0);
        }
        var aspectX = flow.X * w / h;
        var magnitude = Math.Sqrt((aspectX * aspectX) + (flow.Y * flow.Y)) / ArrowSeconds * h;
        return (dx / dirLength * magnitude, dy / dirLength * magnitude);
    }
}
