using System.Runtime.CompilerServices;

namespace LiveWallpaper.Core.Regions.Wand;

/// <summary>Turns a grabbed piece into a simple polygon outline with a bounded number of corners.</summary>
public static class OutlineTracer
{
    private const double ToleranceGrowth = 1.5;

    // Below this a cross product counts as zero. Pixel-corner points on a 2048 px grid differ by
    // at least about 1 / (2048 × 2048) ≈ 2.4e-7, so real turns are never mistaken for collinear.
    private const double CollinearEpsilon = 1e-12;

    // Walking directions in clockwise order (y down): east, south, west, north.
    private static readonly (int Dx, int Dy)[] Steps = [(1, 0), (0, 1), (-1, 0), (0, -1)];

    /// <summary>
    /// The outer boundary of a single hole-free piece, walked along pixel edges, as pixel-corner
    /// points in normalized coordinates (x / Width, y / Height). Clockwise on screen, corners only,
    /// no repeated closing point. Pixels touching only at a corner are treated as joined, so the
    /// ring may touch itself at such a corner but never crosses itself.
    /// </summary>
    /// <exception cref="ArgumentException">The mask is empty.</exception>
    public static IReadOnlyList<RegionPoint> Trace(PixelMask piece) => Trace(piece, 0, 0, piece.Width, piece.Height);

    /// <summary>
    /// <see cref="Trace(PixelMask)"/> for a piece that covers a window of a <paramref name="width"/> ×
    /// <paramref name="height"/> image with its top-left pixel at (<paramref name="left"/>, <paramref name="top"/>):
    /// the points are normalized to the image, as if the piece were placed on it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static IReadOnlyList<RegionPoint> Trace(PixelMask piece, int left, int top, int width, int height)
    {
        var (startX, startY) = piece.FirstSet()
            ?? throw new ArgumentException("The piece has no pixels to trace.", nameof(piece));

        // The first pixel in raster order has nothing above or to its left, so its top-left corner is
        // a convex corner of the outer boundary and only one boundary passes through it. Walking east
        // from there keeps the piece on the right, which is clockwise on screen.
        var points = new List<RegionPoint> { Corner(startX + left, startY + top, width, height) };
        var x = startX;
        var y = startY;
        var direction = 0;
        while (true)
        {
            x += Steps[direction].Dx;
            y += Steps[direction].Dy;
            var next = NextDirection(piece, x, y, direction);
            if (x == startX && y == startY && next == 0)
            {
                return points;
            }
            if (next != direction)
            {
                points.Add(Corner(x + left, y + top, width, height));
            }
            direction = next;
        }
    }

    /// <summary>
    /// Douglas–Peucker on a closed ring, anchored at its two mutually farthest points, with the
    /// tolerance measured in work pixels and raised ×1.5 until the result has at most
    /// <paramref name="maxPoints"/> points and is simple. Keeps the ring's order and only ever keeps
    /// input points. If no tolerance gets there with at least 3 points, returns the ring's bounding box.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Fewer than 3 points, <paramref name="maxPoints"/> below 3, a non-positive size, or a tolerance that is not a positive number.
    /// </exception>
    public static IReadOnlyList<RegionPoint> Simplify(IReadOnlyList<RegionPoint> closed, int maxPoints, double startTolerancePx, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(closed.Count, RegionGeometry.MinPoints, nameof(closed));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPoints, RegionGeometry.MinPoints);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (!double.IsFinite(startTolerancePx) || startTolerancePx <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startTolerancePx), startTolerancePx, "The tolerance must be a positive number of pixels.");
        }

        var pixels = new (double X, double Y)[closed.Count];
        for (var i = 0; i < closed.Count; i++)
        {
            pixels[i] = (closed[i].X * width, closed[i].Y * height);
        }
        var (anchorA, anchorB) = MutuallyFarthest(pixels);

        // Every pass keeps a subset of the previous one's points, so once fewer than 3 remain no larger
        // tolerance can help.
        for (var tolerance = startTolerancePx; ; tolerance *= ToleranceGrowth)
        {
            var kept = new bool[pixels.Length];
            kept[anchorA] = true;
            kept[anchorB] = true;
            KeepFarPoints(pixels, anchorA, anchorB, tolerance, kept);
            KeepFarPoints(pixels, anchorB, anchorA, tolerance, kept);

            var result = new List<RegionPoint>();
            for (var i = 0; i < kept.Length; i++)
            {
                if (kept[i])
                {
                    result.Add(closed[i]);
                }
            }
            if (result.Count < RegionGeometry.MinPoints)
            {
                return BoundingBox(closed);
            }
            if (result.Count <= maxPoints && IsSimple(result))
            {
                return result;
            }
        }
    }

    /// <summary>
    /// Whether the closed polygon is simple: at least 3 points, no two non-adjacent edges touch or
    /// cross, and no edge folds back over its neighbour. O(n²); meant for simplified rings.
    /// </summary>
    public static bool IsSimple(IReadOnlyList<RegionPoint> polygon)
    {
        var n = polygon.Count;
        if (n < RegionGeometry.MinPoints)
        {
            return false;
        }

        for (var i = 0; i < n; i++)
        {
            var previous = polygon[(i + n - 1) % n];
            var vertex = polygon[i];
            var next = polygon[(i + 1) % n];
            var isCollinear = Math.Abs(Cross(previous, vertex, next)) <= CollinearEpsilon;
            var isBackwards = ((vertex.X - previous.X) * (next.X - vertex.X)) + ((vertex.Y - previous.Y) * (next.Y - vertex.Y)) <= 0;
            if (isCollinear && isBackwards)
            {
                return false;
            }
        }

        for (var i = 0; i < n; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % n];
            for (var j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1)
                {
                    continue;
                }
                if (SegmentsTouch(a, b, polygon[j], polygon[(j + 1) % n]))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static RegionPoint Corner(int x, int y, int width, int height) =>
        new((double)x / width, (double)y / height);

    // At corner (x, y) heading in `direction` with the piece on the right, looks at the two pixels
    // ahead. Ahead-left set: turn left (this also joins pixels that touch only at this corner, as
    // 8-connectivity requires). Else ahead-right set: go straight. Else turn right.
    private static int NextDirection(PixelMask piece, int x, int y, int direction)
    {
        var (aheadLeft, aheadRight) = direction switch
        {
            0 => (IsSet(piece, x, y - 1), IsSet(piece, x, y)),
            1 => (IsSet(piece, x, y), IsSet(piece, x - 1, y)),
            2 => (IsSet(piece, x - 1, y), IsSet(piece, x - 1, y - 1)),
            3 => (IsSet(piece, x - 1, y - 1), IsSet(piece, x, y - 1)),
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Direction must be 0-3."),
        };
        if (aheadLeft)
        {
            return (direction + 3) % 4;
        }
        return aheadRight ? direction : (direction + 1) % 4;
    }

    private static bool IsSet(PixelMask piece, int x, int y) =>
        x >= 0 && y >= 0 && x < piece.Width && y < piece.Height && piece[x, y];

    // Repeatedly jumps to the farthest point until the pair is farthest from each other: O(n) per jump,
    // unlike an exact O(n²) diameter over a raw trace with thousands of corners.
    private static (int A, int B) MutuallyFarthest((double X, double Y)[] pixels)
    {
        var a = 0;
        var b = Farthest(pixels, a);
        while (true)
        {
            var c = Farthest(pixels, b);
            if (DistanceSquared(pixels[b], pixels[c]) <= DistanceSquared(pixels[a], pixels[b]))
            {
                return (a, b);
            }
            a = b;
            b = c;
        }
    }

    private static int Farthest((double X, double Y)[] pixels, int from)
    {
        var best = from;
        var bestDistance = -1.0;
        for (var i = 0; i < pixels.Length; i++)
        {
            var distance = DistanceSquared(pixels[from], pixels[i]);
            if (distance > bestDistance)
            {
                best = i;
                bestDistance = distance;
            }
        }
        return best;
    }

    // Douglas–Peucker over the ring stretch from `first` forward (wrapping) to `last`, iterative so a
    // long trace cannot overflow the stack.
    private static void KeepFarPoints((double X, double Y)[] pixels, int first, int last, double tolerance, bool[] kept)
    {
        var n = pixels.Length;
        var span = (last - first + n) % n;
        var stack = new Stack<(int From, int To)>();
        stack.Push((0, span));
        while (stack.Count > 0)
        {
            var (from, to) = stack.Pop();
            if (to - from < 2)
            {
                continue;
            }
            var start = pixels[(first + from) % n];
            var end = pixels[(first + to) % n];
            var farthest = -1;
            var farthestDistance = tolerance;
            for (var offset = from + 1; offset < to; offset++)
            {
                var distance = DistanceToSegment(pixels[(first + offset) % n], start, end);
                if (distance > farthestDistance)
                {
                    farthest = offset;
                    farthestDistance = distance;
                }
            }
            if (farthest < 0)
            {
                continue;
            }
            kept[(first + farthest) % n] = true;
            stack.Push((from, farthest));
            stack.Push((farthest, to));
        }
    }

    private static double DistanceToSegment((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthSquared = (dx * dx) + (dy * dy);
        var t = lengthSquared == 0 ? 0 : Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / lengthSquared, 0, 1);
        return Math.Sqrt(DistanceSquared(p, (a.X + (t * dx), a.Y + (t * dy))));
    }

    private static double DistanceSquared((double X, double Y) a, (double X, double Y) b) =>
        ((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y));

    // Clockwise on screen: top-left, top-right, bottom-right, bottom-left.
    private static IReadOnlyList<RegionPoint> BoundingBox(IReadOnlyList<RegionPoint> points)
    {
        var left = points.Min(static p => p.X);
        var top = points.Min(static p => p.Y);
        var right = points.Max(static p => p.X);
        var bottom = points.Max(static p => p.Y);
        return [new(left, top), new(right, top), new(right, bottom), new(left, bottom)];
    }

    private static double Cross(RegionPoint origin, RegionPoint a, RegionPoint b) =>
        ((a.X - origin.X) * (b.Y - origin.Y)) - ((a.Y - origin.Y) * (b.X - origin.X));

    private static int Orientation(RegionPoint origin, RegionPoint a, RegionPoint b)
    {
        var cross = Cross(origin, a, b);
        return Math.Abs(cross) <= CollinearEpsilon ? 0 : Math.Sign(cross);
    }

    // Closed segments: sharing an endpoint or overlapping collinearly counts as touching.
    private static bool SegmentsTouch(RegionPoint a, RegionPoint b, RegionPoint c, RegionPoint d)
    {
        var abc = Orientation(a, b, c);
        var abd = Orientation(a, b, d);
        var cda = Orientation(c, d, a);
        var cdb = Orientation(c, d, b);
        if (abc * abd < 0 && cda * cdb < 0)
        {
            return true;
        }
        return (abc == 0 && IsWithinBox(a, b, c))
            || (abd == 0 && IsWithinBox(a, b, d))
            || (cda == 0 && IsWithinBox(c, d, a))
            || (cdb == 0 && IsWithinBox(c, d, b));
    }

    // For a point already known to be collinear with the segment: whether it lies on the segment.
    private static bool IsWithinBox(RegionPoint a, RegionPoint b, RegionPoint p) =>
        p.X >= Math.Min(a.X, b.X) && p.X <= Math.Max(a.X, b.X) && p.Y >= Math.Min(a.Y, b.Y) && p.Y <= Math.Max(a.Y, b.Y);
}
