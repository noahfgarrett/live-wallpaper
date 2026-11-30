namespace LiveWallpaper.Core.Regions.Wand;

/// <summary>A pixel rectangle: <see cref="Left"/>/<see cref="Top"/> inclusive, <see cref="Right"/>/<see cref="Bottom"/> exclusive.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    /// <summary>Maps a normalized rect onto a pixel grid, rounding outward and clamping to the grid.</summary>
    public static PixelRect From(NormalizedRect r, int width, int height) => new(
        Math.Clamp((int)Math.Floor(r.Left * width), 0, width),
        Math.Clamp((int)Math.Floor(r.Top * height), 0, height),
        Math.Clamp((int)Math.Ceiling(r.Right * width), 0, width),
        Math.Clamp((int)Math.Ceiling(r.Bottom * height), 0, height));

    /// <summary>Whether the pixel lies inside the rectangle.</summary>
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>The magic wand's colour flood and its size-dependent constants.</summary>
public static class WandGrab
{
    private const int MaxThreshold = 128;
    private const double ClosingRadiusAtMaxSide = 6;
    private const double MinPieceFraction = 0.0005;

    /// <summary>Maps the 0-100 tolerance slider to the largest allowed per-channel difference.</summary>
    public static int ThresholdFor(double tolerancePct) =>
        (int)Math.Round(tolerancePct * MaxThreshold / 100, MidpointRounding.AwayFromZero);

    /// <summary>The gap-closing radius for a work image: 6 px at a 2048 px long side, scaled, at least 1.</summary>
    public static int ClosingRadiusFor(int width, int height) =>
        Math.Max(1, (int)Math.Round(ClosingRadiusAtMaxSide * Math.Max(width, height) / WandImage.MaxLongSide, MidpointRounding.AwayFromZero));

    /// <summary>The smallest piece worth keeping: 0.05 % of the image area, at least 1 pixel.</summary>
    public static int MinPiecePixels(int width, int height) =>
        Math.Max(1, (int)Math.Ceiling(MinPieceFraction * width * height));

    /// <summary>The mean colour of the 3 × 3 pixels around a seed, clipped at the image edges.</summary>
    public static (byte B, byte G, byte R) SeedColour(WandImage image, int x, int y)
    {
        long sumB = 0;
        long sumG = 0;
        long sumR = 0;
        var n = 0;
        for (var py = Math.Max(0, y - 1); py <= Math.Min(image.Height - 1, y + 1); py++)
        {
            for (var px = Math.Max(0, x - 1); px <= Math.Min(image.Width - 1, x + 1); px++)
            {
                var i = ((py * image.Width) + px) * 4;
                sumB += image.Bgra[i];
                sumG += image.Bgra[i + 1];
                sumR += image.Bgra[i + 2];
                n++;
            }
        }
        return (Mean(sumB, n), Mean(sumG, n), Mean(sumR, n));
    }

    /// <summary>
    /// Adds to <paramref name="into"/> every 8-connected pixel inside <paramref name="limit"/> whose colour is within
    /// <paramref name="threshold"/> (largest per-channel difference) of the seed colour. Pixels already in
    /// <paramref name="into"/> are treated as visited. Does nothing when the seed is outside the limit.
    /// </summary>
    public static void Flood(WandImage image, int x, int y, int threshold, PixelRect limit, PixelMask into)
    {
        if (!limit.Contains(x, y) || x < 0 || y < 0 || x >= image.Width || y >= image.Height)
        {
            return;
        }

        var seed = SeedColour(image, x, y);
        var left = Math.Max(0, limit.Left);
        var top = Math.Max(0, limit.Top);
        var right = Math.Min(image.Width, limit.Right);
        var bottom = Math.Min(image.Height, limit.Bottom);

        // Scanline fill: claim the whole run of claimable pixels through each seed, then queue one seed per run
        // of claimable pixels on the rows above and below that touches it, corners included (8-connected).
        var width = image.Width;
        var stack = new Stack<int>();
        stack.Push((y * width) + x);
        while (stack.Count > 0)
        {
            var index = stack.Pop();
            var cx = index % width;
            var cy = index / width;
            if (!IsClaimable(image, seed, threshold, into, cx, cy))
            {
                continue;
            }
            var runLeft = cx;
            while (runLeft > left && IsClaimable(image, seed, threshold, into, runLeft - 1, cy))
            {
                runLeft--;
            }
            var runRight = cx + 1;
            while (runRight < right && IsClaimable(image, seed, threshold, into, runRight, cy))
            {
                runRight++;
            }
            into.SetRun(cy, runLeft, runRight);

            var touchLeft = Math.Max(left, runLeft - 1);
            var touchRight = Math.Min(right, runRight + 1);
            for (var ny = cy - 1; ny <= cy + 1; ny += 2)
            {
                if (ny < top || ny >= bottom)
                {
                    continue;
                }
                var isInRun = false;
                for (var nx = touchLeft; nx < touchRight; nx++)
                {
                    var isClaimable = IsClaimable(image, seed, threshold, into, nx, ny);
                    if (isClaimable && !isInRun)
                    {
                        stack.Push((ny * width) + nx);
                    }
                    isInRun = isClaimable;
                }
            }
        }
    }

    // Not grabbed yet, and within the threshold of the seed colour on every channel.
    private static bool IsClaimable(WandImage image, (byte B, byte G, byte R) seed, int threshold, PixelMask into, int x, int y)
    {
        if (into[x, y])
        {
            return false;
        }
        var i = ((y * image.Width) + x) * 4;
        var bgra = image.Bgra;
        return Math.Abs(bgra[i] - seed.B) <= threshold
            && Math.Abs(bgra[i + 1] - seed.G) <= threshold
            && Math.Abs(bgra[i + 2] - seed.R) <= threshold;
    }

    private static byte Mean(long sum, int n) => (byte)((sum + (n / 2)) / n);
}

/// <summary>One brush stroke: each sample floods from its own colour and the union of the floods is the grab.</summary>
public sealed class WandStroke(WandImage image, int threshold, PixelRect limit)
{
    /// <summary>The pixels grabbed so far.</summary>
    public PixelMask Grab { get; } = new(image.Width, image.Height);

    /// <summary>Floods from a work-image pixel; ignored when it is outside the image or the limit, or already grabbed.</summary>
    public void AddSample(int x, int y)
    {
        if (x < 0 || y < 0 || x >= image.Width || y >= image.Height || !limit.Contains(x, y) || Grab[x, y])
        {
            return;
        }
        WandGrab.Flood(image, x, y, threshold, limit, Grab);
    }

    /// <summary>Points along the segment after <paramref name="fromScreen"/>, every <paramref name="spacingPx"/>, always ending at <paramref name="toScreen"/>.</summary>
    public static IReadOnlyList<RegionPoint> SamplePath(RegionPoint fromScreen, RegionPoint toScreen, double spacingPx = 4)
    {
        var dx = toScreen.X - fromScreen.X;
        var dy = toScreen.Y - fromScreen.Y;
        var length = Math.Sqrt((dx * dx) + (dy * dy));
        var points = new List<RegionPoint>();
        for (var d = spacingPx; d < length; d += spacingPx)
        {
            var t = d / length;
            points.Add(new RegionPoint(fromScreen.X + (dx * t), fromScreen.Y + (dy * t)));
        }
        points.Add(toScreen);
        return points;
    }
}
