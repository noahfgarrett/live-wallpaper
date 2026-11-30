using System.Drawing;
using LiveWallpaper.Core.Regions;

namespace LiveWallpaper.Core.Lights;

/// <summary>
/// Finds the bright bulbs (string lights, lanterns) in a photo, inside the user's lights regions.
/// The image is the whole, uncropped photo at detection size (<see cref="DetectionSize"/>); results are normalized
/// so one list serves every monitor and the editor preview.
/// </summary>
public static class LightFinder
{
    public const int MaxBulbs = 4000;
    public const int MaxLongSide = 4096;

    private const double ReferenceHeight = 1080;
    private const double BoxRadiusAtReference = 8;
    private const double MinSeparationAtReference = 2.5;
    private const double MinSeparationPx = 2;
    private const double BlobFraction = 0.5;
    private const int PeakHalfWindow = 2;
    private const float DescentTolerance = 0.02f;
    private const byte MaskThreshold = 128;
    private const int SeedQuantum = 2048;
    // The colour is the mean of the 7 × 7 window: bulb cores are clipped to white, and the window takes in the warm glow.
    private const int ColourHalfWindow = 3;

    // The isolation ring (IsIsolated): radius max(4, Rmax + 1) px, one sample per pixel of circumference (at least 24).
    private const int MinRingSamples = 24;
    private const double MinRingRadiusPx = 4;
    private const int RingMaxRuns = 2;
    private const double RingMaxFraction = 0.25;

    private readonly record struct Peak(float Luminance, int X, int Y);

    /// <summary>The size to decode a source image at: the long side capped at 4096, never upscaled.</summary>
    public static (int Width, int Height) DetectionSize(int sourceWidth, int sourceHeight)
    {
        var longSide = Math.Max(sourceWidth, sourceHeight);
        if (longSide <= MaxLongSide)
        {
            return (sourceWidth, sourceHeight);
        }
        var scale = (double)MaxLongSide / longSide;
        return (Math.Max(1, (int)Math.Round(sourceWidth * scale)), Math.Max(1, (int)Math.Round(sourceHeight * scale)));
    }

    /// <summary>Maps a bulb to screen pixels: centre x, centre y, radius in pixels, 0.</summary>
    public static RectangleF ToScreen(Bulb bulb, RectangleF imageBounds) => new(
        imageBounds.X + (bulb.X * imageBounds.Width),
        imageBounds.Y + (bulb.Y * imageBounds.Height),
        bulb.Radius * imageBounds.Height,
        0);

    /// <summary>Finds bulbs in a BGRA image. Sensitivity is 0 to 100: higher accepts dimmer, lower-contrast and bigger bright spots.</summary>
    public static LightList Find(ReadOnlySpan<byte> bgra, int width, int height, int stride, RegionSet regions, double sensitivityPct)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width and height must be positive.");
        }
        if (stride < width * 4 || bgra.Length < (((long)(height - 1)) * stride) + (width * 4L))
        {
            throw new ArgumentException("The pixel buffer is smaller than the stated size.", nameof(bgra));
        }

        var mask = RegionMask.Build(regions, new RectangleF(0, 0, width, height), new Size(width, height));
        if (mask is null)
        {
            return LightList.Empty;
        }

        var s = Math.Clamp(sensitivityPct, 0, 100) / 100;
        var scale = height / ReferenceHeight;
        var lMin = (float)Lerp(0.97, 0.80, s);
        var deltaL = (float)Lerp(0.30, 0.10, s);
        var maxRadius = Lerp(4, 14, s) * scale;
        var boxRadius = (int)Math.Round(BoxRadiusAtReference * scale);
        var minSeparation = Math.Max(MinSeparationPx, MinSeparationAtReference * scale);
        var ring = new Ring(Math.Max(MinRingRadiusPx, maxRadius + 1));
        // The scanned area is padded by what the box blur and a bulb's measuring can reach.
        var measureReach = (2 * (int)Math.Ceiling(maxRadius)) + 1;

        if (!TryFindMaskBounds(mask, width, height, out var scanX0, out var scanY0, out var scanX1, out var scanY1))
        {
            return LightList.Empty;
        }

        // Luminance and the summed-area table only cover the scanned area plus what the box blur and the radius
        // measurement can reach, so small regions on a big photo stay cheap.
        var margin = boxRadius + measureReach + 2;
        var areaX0 = Math.Max(0, scanX0 - margin);
        var areaY0 = Math.Max(0, scanY0 - margin);
        var areaX1 = Math.Min(width, scanX1 + margin);
        var areaY1 = Math.Min(height, scanY1 + margin);
        var area = new Area(areaX0, areaY0, areaX1 - areaX0, areaY1 - areaY0);

        var luminance = new float[area.Width * area.Height];
        var table = new double[(area.Width + 1) * (area.Height + 1)];
        BuildLuminance(bgra, stride, area, luminance, table);

        var peaks = FindPeaks(mask, width, height, area, luminance, table, boxRadius, lMin, deltaL, scanX0, scanY0, scanX1, scanY1);
        peaks.Sort(static (a, b) =>
        {
            var byLuminance = b.Luminance.CompareTo(a.Luminance);
            if (byLuminance != 0)
            {
                return byLuminance;
            }
            return a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X);
        });

        var bulbs = new List<Bulb>();
        var cell = Math.Max(1, (int)Math.Ceiling(minSeparation));
        var grid = new SeparationGrid(width, height, cell, minSeparation);
        var claimed = new byte[luminance.Length];
        var queue = new List<int>();
        foreach (var peak in peaks)
        {
            // A peak inside an earlier bulb's (or too-large blob's) measured area is a tied twin of it.
            if (claimed[((peak.Y - area.Y) * area.Width) + peak.X - area.X] != 0 || grid.Conflicts(peak.X, peak.Y))
            {
                continue;
            }
            var background = BoxAverage(table, area, peak.X, peak.Y, boxRadius);
            if (!IsIsolated(luminance, area, peak, background, ring))
            {
                continue;
            }
            var isBulb = TryMeasure(luminance, claimed, queue, area, peak, background, maxRadius, out var cx, out var cy, out var radius);
            if (!isBulb)
            {
                continue;
            }
            grid.Add(peak.X, peak.Y);
            var colourX = Math.Clamp((int)Math.Floor(cx), 0, width - 1);
            var colourY = Math.Clamp((int)Math.Floor(cy), 0, height - 1);
            bulbs.Add(MakeBulb(bgra, width, height, stride, colourX, colourY, (float)cx, (float)cy, (float)Math.Min(maxRadius, radius)));
            if (bulbs.Count >= MaxBulbs)
            {
                break;
            }
        }
        return bulbs.Count == 0 ? LightList.Empty : new LightList(bulbs);
    }

    private readonly record struct Area(int X, int Y, int Width, int Height);

    private static double Lerp(double from, double to, double t) => from + ((to - from) * t);

    /// <summary>
    /// The isolation ring test. A bulb is a spot: on a ring just outside the largest allowed bulb, the pixels above
    /// B + 0.5 × (L − B) form at most two arcs (the string it hangs on, crossing the ring twice, or its neighbours on
    /// that string), and those arcs cover at most a quarter of the ring. Speckled snow crosses the ring as many short
    /// arcs, and the edge of a bright area as one long arc. Pixels outside the area count as dark.
    /// </summary>
    private static bool IsIsolated(float[] luminance, Area area, Peak peak, float background, Ring ring)
    {
        var threshold = background + (BlobFraction * (peak.Luminance - background));
        var samples = ring.Offsets.Length;
        var bright = 0;
        var runs = 0;
        var first = false;
        var previous = false;
        for (var i = 0; i < samples; i++)
        {
            var (dx, dy) = ring.Offsets[i];
            var x = peak.X + dx - area.X;
            var y = peak.Y + dy - area.Y;
            var isBright = x >= 0 && y >= 0 && x < area.Width && y < area.Height && luminance[(y * area.Width) + x] > threshold;
            if (isBright)
            {
                bright++;
                if (!previous)
                {
                    runs++;
                }
            }
            if (i == 0)
            {
                first = isBright;
            }
            previous = isBright;
        }
        // An arc that crosses the ring's first sample was counted twice, once at each end.
        if (first && previous && runs > 1)
        {
            runs--;
        }
        return runs <= RingMaxRuns && bright <= RingMaxFraction * samples;
    }

    /// <summary>The pixel offsets of a ring, about one sample per pixel of its circumference and never fewer than 24.</summary>
    private sealed class Ring
    {
        public Ring(double radius)
        {
            var count = Math.Max(MinRingSamples, (int)Math.Ceiling(2 * Math.PI * radius));
            Offsets = new (int X, int Y)[count];
            for (var i = 0; i < count; i++)
            {
                var angle = 2 * Math.PI * i / count;
                Offsets[i] = ((int)Math.Round(radius * Math.Cos(angle)), (int)Math.Round(radius * Math.Sin(angle)));
            }
        }

        public (int X, int Y)[] Offsets { get; }
    }

    /// <summary>The pixel bounds of everything the mask shows; false when it shows nothing.</summary>
    private static bool TryFindMaskBounds(MaskImage mask, int width, int height, out int x0, out int y0, out int x1, out int y1)
    {
        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < mask.Height; y++)
        {
            var row = mask.Pixels.AsSpan(y * mask.Width, mask.Width);
            for (var x = 0; x < row.Length; x++)
            {
                if (row[x] >= MaskThreshold)
                {
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                }
            }
        }
        if (maxX < 0)
        {
            x0 = y0 = x1 = y1 = 0;
            return false;
        }
        x0 = (int)((long)minX * width / mask.Width);
        y0 = (int)((long)minY * height / mask.Height);
        x1 = Math.Min(width, (int)(((long)(maxX + 1) * width / mask.Width) + 1));
        y1 = Math.Min(height, (int)(((long)(maxY + 1) * height / mask.Height) + 1));
        return true;
    }

    private static void BuildLuminance(ReadOnlySpan<byte> bgra, int stride, Area area, float[] luminance, double[] table)
    {
        const float Red = 0.2126f / 255f;
        const float Green = 0.7152f / 255f;
        const float Blue = 0.0722f / 255f;
        var tableStride = area.Width + 1;
        for (var y = 0; y < area.Height; y++)
        {
            var source = bgra.Slice(((area.Y + y) * stride) + (area.X * 4), area.Width * 4);
            var row = y * area.Width;
            var rowSum = 0.0;
            for (var x = 0; x < area.Width; x++)
            {
                var i = x * 4;
                var l = (source[i + 2] * Red) + (source[i + 1] * Green) + (source[i] * Blue);
                luminance[row + x] = l;
                rowSum += l;
                table[((y + 1) * tableStride) + x + 1] = table[(y * tableStride) + x + 1] + rowSum;
            }
        }
    }

    /// <summary>The mean luminance of the (2r+1)² box around an image pixel, clipped to the area.</summary>
    private static float BoxAverage(double[] table, Area area, int x, int y, int radius)
    {
        var tableStride = area.Width + 1;
        var x0 = Math.Max(0, x - area.X - radius);
        var y0 = Math.Max(0, y - area.Y - radius);
        var x1 = Math.Min(area.Width, x - area.X + radius + 1);
        var y1 = Math.Min(area.Height, y - area.Y + radius + 1);
        var sum = table[(y1 * tableStride) + x1] - table[(y0 * tableStride) + x1] - table[(y1 * tableStride) + x0] + table[(y0 * tableStride) + x0];
        return (float)(sum / ((double)(x1 - x0) * (y1 - y0)));
    }

    private static List<Peak> FindPeaks(
        MaskImage mask, int width, int height, Area area, float[] luminance, double[] table,
        int boxRadius, float lMin, float deltaL, int scanX0, int scanY0, int scanX1, int scanY1)
    {
        var peaks = new List<Peak>();
        for (var y = scanY0; y < scanY1; y++)
        {
            var maskRow = (int)((long)y * mask.Height / height) * mask.Width;
            var row = (y - area.Y) * area.Width;
            for (var x = scanX0; x < scanX1; x++)
            {
                var l = luminance[row + x - area.X];
                if (l < lMin || mask.Pixels[maskRow + (int)((long)x * mask.Width / width)] < MaskThreshold)
                {
                    continue;
                }
                if (l - BoxAverage(table, area, x, y, boxRadius) < deltaL || !IsLocalMaximum(luminance, area, x, y, l))
                {
                    continue;
                }
                peaks.Add(new Peak(l, x, y));
            }
        }
        return peaks;
    }

    /// <summary>
    /// True when no pixel in the 5 × 5 neighbourhood is brighter. Equal pixels do not disqualify, so every pixel of a
    /// flat (saturated) bulb top is a candidate and neighbouring flat bulbs cannot hide each other; the twins of one
    /// plateau are dropped later, because measuring the first one claims the whole plateau.
    /// </summary>
    private static bool IsLocalMaximum(float[] luminance, Area area, int x, int y, float l)
    {
        var y0 = Math.Max(0, y - area.Y - PeakHalfWindow);
        var y1 = Math.Min(area.Height - 1, y - area.Y + PeakHalfWindow);
        var x0 = Math.Max(0, x - area.X - PeakHalfWindow);
        var x1 = Math.Min(area.Width - 1, x - area.X + PeakHalfWindow);
        for (var ny = y0; ny <= y1; ny++)
        {
            for (var nx = x0; nx <= x1; nx++)
            {
                if (luminance[(ny * area.Width) + nx] > l)
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>
    /// Measures a bulb as the pixels above B + 0.5 × (L − B) that connect to the peak (8-connected) without rising
    /// (beyond a small noise tolerance) on the way down. Bulbs only a few pixels apart, separated by a saddle, stay
    /// separate, and the measured set is the bulb's own. A set whose equivalent circle, sqrt(count/π), is bigger than
    /// Rmax is not a bulb at this sensitivity (a lit window, not a lantern) and is excluded, not clamped.
    /// Every pixel of the set is claimed, bulb or not, and claimed pixels block later floods: each pixel is visited
    /// once per call, so a huge saturated blob costs one pass however many of its pixels are candidate peaks, and the
    /// other tied peaks of a blob are skipped by the caller.
    /// </summary>
    private static bool TryMeasure(
        float[] luminance, byte[] claimed, List<int> queue, Area area, Peak peak, float background, double maxRadius,
        out double centreX, out double centreY, out double radius)
    {
        var threshold = background + (BlobFraction * (peak.Luminance - background));
        queue.Clear();
        var start = ((peak.Y - area.Y) * area.Width) + peak.X - area.X;
        queue.Add(start);
        claimed[start] = 1;
        var sumX = 0L;
        var sumY = 0L;
        for (var head = 0; head < queue.Count; head++)
        {
            var index = queue[head];
            var x = index % area.Width;
            var y = index / area.Width;
            sumX += x;
            sumY += y;
            var ceiling = luminance[index] + DescentTolerance;
            for (var ny = Math.Max(0, y - 1); ny <= Math.Min(area.Height - 1, y + 1); ny++)
            {
                for (var nx = Math.Max(0, x - 1); nx <= Math.Min(area.Width - 1, x + 1); nx++)
                {
                    var n = (ny * area.Width) + nx;
                    if (claimed[n] != 0 || luminance[n] < threshold || luminance[n] > ceiling)
                    {
                        continue;
                    }
                    claimed[n] = 1;
                    queue.Add(n);
                }
            }
        }

        var count = queue.Count;
        var equivalentRadius = Math.Sqrt(count / Math.PI);
        if (equivalentRadius > maxRadius)
        {
            centreX = centreY = radius = 0;
            return false;
        }
        centreX = area.X + ((double)sumX / count) + 0.5;
        centreY = area.Y + ((double)sumY / count) + 0.5;
        radius = Math.Max(1, equivalentRadius);
        return true;
    }

    private static Bulb MakeBulb(ReadOnlySpan<byte> bgra, int width, int height, int stride, int px, int py, float cx, float cy, float radius)
    {
        var sumR = 0;
        var sumG = 0;
        var sumB = 0;
        for (var y = Math.Max(0, py - ColourHalfWindow); y <= Math.Min(height - 1, py + ColourHalfWindow); y++)
        {
            for (var x = Math.Max(0, px - ColourHalfWindow); x <= Math.Min(width - 1, px + ColourHalfWindow); x++)
            {
                var i = (y * stride) + (x * 4);
                sumB += bgra[i];
                sumG += bgra[i + 1];
                sumR += bgra[i + 2];
            }
        }
        float r = sumR;
        float g = sumG;
        float b = sumB;
        var brightest = Math.Max(r, Math.Max(g, b));
        if (brightest <= 0)
        {
            r = g = b = 1;
        }
        else
        {
            r /= brightest;
            g /= brightest;
            b /= brightest;
        }
        var x01 = cx / width;
        var y01 = cy / height;
        return new Bulb(x01, y01, radius / height, r, g, b, SeedFor(x01, y01));
    }

    private static uint SeedFor(float x, float y)
    {
        var qx = (uint)Math.Round(x * SeedQuantum);
        var qy = (uint)Math.Round(y * SeedQuantum);
        var hash = (qx * 0x9E3779B1u) ^ (qy * 0x85EBCA77u);
        hash ^= hash >> 15;
        hash *= 0x2C1B3C6Du;
        hash ^= hash >> 12;
        return hash;
    }

    /// <summary>A bucket grid that answers "is an accepted peak closer than minSeparation?" in constant time.</summary>
    private sealed class SeparationGrid
    {
        private readonly int _cell;
        private readonly int _columns;
        private readonly int _rows;
        private readonly double _minSquared;
        private readonly int[] _head;
        private readonly List<int> _next = [];
        private readonly List<(int X, int Y)> _points = [];

        public SeparationGrid(int width, int height, int cell, double minSeparation)
        {
            _cell = cell;
            _columns = (width / cell) + 1;
            _rows = (height / cell) + 1;
            _minSquared = minSeparation * minSeparation;
            _head = new int[_columns * _rows];
            Array.Fill(_head, -1);
        }

        /// <summary>True when an added point is closer than the separation.</summary>
        public bool Conflicts(int x, int y)
        {
            var column = x / _cell;
            var row = y / _cell;
            for (var r = Math.Max(0, row - 1); r <= Math.Min(_rows - 1, row + 1); r++)
            {
                for (var c = Math.Max(0, column - 1); c <= Math.Min(_columns - 1, column + 1); c++)
                {
                    for (var i = _head[(r * _columns) + c]; i >= 0; i = _next[i])
                    {
                        var dx = _points[i].X - x;
                        var dy = _points[i].Y - y;
                        if ((dx * dx) + (dy * dy) < _minSquared)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        public void Add(int x, int y)
        {
            var slot = ((y / _cell) * _columns) + (x / _cell);
            _next.Add(_head[slot]);
            _points.Add((x, y));
            _head[slot] = _points.Count - 1;
        }
    }
}
