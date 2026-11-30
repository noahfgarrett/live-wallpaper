using System.Drawing;
using LiveWallpaper.Core.Regions;

namespace LiveWallpaper.Core.Wind;

/// <summary>
/// Red and green hold the arrow's unit direction on screen, blue the peak amplitude in target pixels before the
/// Sway multiplier, and alpha the height weight (0 at a region's bottom, 1 at its top). Four floats per cell.
/// </summary>
public sealed record WindImage(int Width, int Height, float[] Pixels);

/// <summary>Rasterizes wind regions into a quarter-resolution field of direction, amplitude and height weight.</summary>
public static class WindField
{
    public const int Downscale = 4;

    /// <summary>
    /// Peak sway as a fraction of the displayed image height, per image height of arrow. Tuned in the M6 spike: the
    /// design's 0.08 gave about 3 px of visible tip swing at 1080 p, and 0.12 (about 5 px) still read as "super subtle".
    /// </summary>
    public const double AmplitudePerArrow = 0.18;

    /// <summary>
    /// The most peak sway per pixel of region height, per unit of the arrow's vertical part. Along a vertical arrow the
    /// height weight ramps the sway from 0 at the region's bottom to full at its top (up to 1.5 / region height per px),
    /// so a long arrow on a short region would fold the photo; at Sway 100 with full gusts and rock (×2 × 1.55) this keeps
    /// that gradient near 0.4.
    /// </summary>
    public const double MaxPeakPerRegionHeight = 0.09;

    private const int Channels = 4;
    private const double HeightExponent = 1.5;

    /// <returns>The field, or null when there are no regions.</returns>
    public static WindImage? Build(RegionSet wind, RectangleF imageBounds, Size target)
    {
        if (target.Width <= 0 || target.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), target, "Width and height must be positive.");
        }
        if (wind.Regions.Count == 0 || imageBounds.Width <= 0 || imageBounds.Height <= 0)
        {
            return null;
        }

        var width = (target.Width + Downscale - 1) / Downscale;
        var height = (target.Height + Downscale - 1) / Downscale;
        var pixels = new float[width * height * Channels];
        var crossings = new List<double>();
        foreach (var region in wind.Regions)
        {
            Paint(region, imageBounds, width, height, pixels, crossings);
        }
        return new WindImage(width, height, pixels);
    }

    private static void Paint(Region region, RectangleF bounds, int width, int height, float[] pixels, List<double> crossings)
    {
        if (region.Flow is not { } flow || region.Points.Count < 3)
        {
            return;
        }

        var dx = flow.X * bounds.Width;
        var dy = flow.Y * bounds.Height;
        var dirLength = Math.Sqrt((dx * dx) + (dy * dy));
        if (dirLength <= 0 || !double.IsFinite(dirLength))
        {
            return;
        }
        var aspectX = flow.X * bounds.Width / bounds.Height;
        var arrowLength = Math.Sqrt((aspectX * aspectX) + (flow.Y * flow.Y));
        var dirX = (float)(dx / dirLength);
        var dirY = (float)(dy / dirLength);

        var points = region.Points;
        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        var minY = points.Min(p => p.Y);
        var maxY = points.Max(p => p.Y);
        var regionTop = (minY * bounds.Height) + bounds.Y;
        var regionBottom = (maxY * bounds.Height) + bounds.Y;
        var regionSpan = regionBottom - regionTop;
        if (regionSpan <= 0)
        {
            return;
        }
        var peak = (float)Math.Min(
            arrowLength * AmplitudePerArrow * bounds.Height,
            MaxPeakPerRegionHeight * regionSpan / Math.Max(Math.Abs(dy / dirLength), 1e-3));

        var left = Math.Max(0, (int)Math.Floor((((minX * bounds.Width) + bounds.X) / Downscale) - 1));
        var right = Math.Min(width - 1, (int)Math.Ceiling((((maxX * bounds.Width) + bounds.X) / Downscale) + 1));
        var top = Math.Max(0, (int)Math.Floor((regionTop / Downscale) - 1));
        var bottom = Math.Min(height - 1, (int)Math.Ceiling((regionBottom / Downscale) + 1));

        for (var y = top; y <= bottom; y++)
        {
            var py = (y + 0.5) * Downscale;
            var ny = (py - bounds.Y) / bounds.Height;
            crossings.Clear();
            for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
            {
                var a = points[i];
                var b = points[j];
                if ((a.Y > ny) != (b.Y > ny))
                {
                    crossings.Add(((b.X - a.X) * (ny - a.Y) / (b.Y - a.Y)) + a.X);
                }
            }
            if (crossings.Count == 0)
            {
                continue;
            }
            crossings.Sort();

            var h = Math.Clamp((regionBottom - py) / regionSpan, 0, 1);
            var weight = (float)Math.Pow(h, HeightExponent);

            // Even-odd, matching RegionGeometry.ContainsPoint: a cell is inside when an odd number of crossings lie at or left of it.
            var next = 0;
            for (var x = left; x <= right; x++)
            {
                var nx = (((x + 0.5) * Downscale) - bounds.X) / bounds.Width;
                while (next < crossings.Count && crossings[next] <= nx)
                {
                    next++;
                }
                if ((next & 1) == 0)
                {
                    continue;
                }
                var index = ((y * width) + x) * Channels;
                pixels[index] = dirX;
                pixels[index + 1] = dirY;
                pixels[index + 2] = peak;
                pixels[index + 3] = weight;
            }
        }
    }
}
