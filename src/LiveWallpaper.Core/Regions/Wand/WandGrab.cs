using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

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
    /// <paramref name="threshold"/> (largest per-channel difference) of the seed colour: the 3 × 3 mean around the
    /// seed, or the seed pixel's own colour when that pixel is not within the threshold of the mean (a speck in a
    /// texture), so the seed pixel is always grabbed. Pixels already in <paramref name="into"/> are no barrier: the
    /// flood runs through them as if <paramref name="into"/> were empty, so a brush stroke grabs the union of its
    /// samples' floods. Does nothing when the seed is outside the limit.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="into"/> is not the image's size.</exception>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Flood(WandImage image, int x, int y, int threshold, PixelRect limit, PixelMask into)
    {
        if (into.Width != image.Width || into.Height != image.Height)
        {
            throw new ArgumentException("The mask must be the image's size.", nameof(into));
        }
        // A negative threshold matches nothing, not even the seed.
        if (!limit.Contains(x, y) || x < 0 || y < 0 || x >= image.Width || y >= image.Height || threshold < 0)
        {
            return;
        }

        var seed = ReferenceColour(image, x, y, threshold);
        var left = Math.Max(0, limit.Left);
        var top = Math.Max(0, limit.Top);
        var right = Math.Min(image.Width, limit.Right);
        var bottom = Math.Min(image.Height, limit.Bottom);
        var width = image.Width;

        // Claimable (1) or not (0) per pixel, worked out a whole row at a time when the fill first reaches the
        // row; only columns left..right of ready rows are ever read. Claiming clears the run again.
        var claimable = ArrayPool<byte>.Shared.Rent(width * image.Height);
        var isRowReady = new bool[image.Height];
        var matcher = new RowMatcher(seed, Math.Min(threshold, byte.MaxValue));
        try
        {
            // The seed pixel matches its own reference colour, so it is always claimable.
            ReadyRow(y);

            // Scanline fill: claim the whole run of claimable pixels through each seed, then queue one seed per run
            // of claimable pixels on the rows above and below that touches it, corners included (8-connected).
            var stack = new Stack<int>();
            stack.Push((y * width) + x);
            while (stack.Count > 0)
            {
                var index = stack.Pop();
                if (claimable[index] == 0)
                {
                    continue;
                }
                var cy = index / width;
                var cx = index - (cy * width);
                var rowStart = cy * width;
                var before = claimable.AsSpan(rowStart + left, cx - left).LastIndexOf((byte)0);
                var runLeft = before < 0 ? left : left + before + 1;
                var after = claimable.AsSpan(index, right - cx).IndexOf((byte)0);
                var runRight = after < 0 ? right : cx + after;
                claimable.AsSpan(rowStart + runLeft, runRight - runLeft).Clear();
                into.SetRun(cy, runLeft, runRight);

                var touchLeft = Math.Max(left, runLeft - 1);
                var touchRight = Math.Min(right, runRight + 1);
                for (var ny = cy - 1; ny <= cy + 1; ny += 2)
                {
                    if (ny < top || ny >= bottom)
                    {
                        continue;
                    }
                    ReadyRow(ny);
                    var touching = claimable.AsSpan((ny * width) + touchLeft, touchRight - touchLeft);
                    var offset = 0;
                    while (offset < touching.Length)
                    {
                        var runStart = touching[offset..].IndexOf((byte)1);
                        if (runStart < 0)
                        {
                            break;
                        }
                        offset += runStart;
                        stack.Push((ny * width) + touchLeft + offset);
                        var runEnd = touching[offset..].IndexOf((byte)0);
                        if (runEnd < 0)
                        {
                            break;
                        }
                        offset += runEnd;
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(claimable);
        }

        void ReadyRow(int row)
        {
            if (isRowReady[row])
            {
                return;
            }
            isRowReady[row] = true;
            matcher.Match(
                image.Bgra.AsSpan(((row * width) + left) * 4, (right - left) * 4),
                claimable.AsSpan((row * width) + left, right - left));
        }
    }

    // The colour a flood matches against: the 3 × 3 mean, unless the seed pixel itself is too far from it.
    private static (byte B, byte G, byte R) ReferenceColour(WandImage image, int x, int y, int threshold)
    {
        var mean = SeedColour(image, x, y);
        var i = ((y * image.Width) + x) * 4;
        var own = (B: image.Bgra[i], G: image.Bgra[i + 1], R: image.Bgra[i + 2]);
        var isOwnWithin = Math.Abs(own.B - mean.B) <= threshold
            && Math.Abs(own.G - mean.G) <= threshold
            && Math.Abs(own.R - mean.R) <= threshold;
        return isOwnWithin ? mean : own;
    }

    // Marks which pixels of a row stretch are claimable: within the threshold of the seed colour on each of B, G
    // and R (alpha is ignored). Sixteen pixels at a time where vectors are fast.
    private readonly struct RowMatcher
    {
        private const int PixelsPerStep = 16;

        private readonly (byte B, byte G, byte R) _seed;
        private readonly int _threshold;
        private readonly Vector128<byte> _seedVector;
        private readonly Vector128<byte> _limitVector;

        public RowMatcher((byte B, byte G, byte R) seed, int threshold)
        {
            _seed = seed;
            _threshold = threshold;
            var limit = (byte)threshold;
            _seedVector = Vector128.Create(seed.B, seed.G, seed.R, 0, seed.B, seed.G, seed.R, 0, seed.B, seed.G, seed.R, 0, seed.B, seed.G, seed.R, 0);
            // Alpha's limit is 255, so it always passes.
            _limitVector = Vector128.Create(limit, limit, limit, byte.MaxValue, limit, limit, limit, byte.MaxValue, limit, limit, limit, byte.MaxValue, limit, limit, limit, byte.MaxValue);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Match(ReadOnlySpan<byte> bgra, Span<byte> claimable)
        {
            var i = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                for (; i + PixelsPerStep <= claimable.Length; i += PixelsPerStep)
                {
                    var bytes = i * 4;
                    var low = Vector128.Narrow(PixelsWithin(bgra.Slice(bytes, 16)), PixelsWithin(bgra.Slice(bytes + 16, 16)));
                    var high = Vector128.Narrow(PixelsWithin(bgra.Slice(bytes + 32, 16)), PixelsWithin(bgra.Slice(bytes + 48, 16)));
                    (Vector128.Narrow(low, high) & Vector128<byte>.One).CopyTo(claimable.Slice(i, PixelsPerStep));
                }
            }
            for (; i < claimable.Length; i++)
            {
                var p = i * 4;
                var isWithin = Math.Abs(bgra[p] - _seed.B) <= _threshold
                    && Math.Abs(bgra[p + 1] - _seed.G) <= _threshold
                    && Math.Abs(bgra[p + 2] - _seed.R) <= _threshold;
                claimable[i] = isWithin ? (byte)1 : (byte)0;
            }
        }

        // Four pixels: all bits set in a pixel's lane when every channel is within its limit.
        private Vector128<uint> PixelsWithin(ReadOnlySpan<byte> fourPixels)
        {
            var pixels = Vector128.Create(fourPixels);
            var difference = Vector128.Max(pixels, _seedVector) - Vector128.Min(pixels, _seedVector);
            var isWithin = Vector128.LessThanOrEqual(difference, _limitVector);
            return Vector128.Equals(isWithin.AsUInt32(), Vector128<uint>.AllBitsSet);
        }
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
