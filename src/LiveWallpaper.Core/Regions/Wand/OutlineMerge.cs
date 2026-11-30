namespace LiveWallpaper.Core.Regions.Wand;

/// <summary>The outline of a region after a wand grab changed it.</summary>
/// <param name="Points">The new outline in normalized coordinates, simple, with 3 to the requested maximum number of corners.</param>
/// <param name="WasFullySimplified">
/// True when the user's corners could not be kept and the whole outline was re-simplified from the
/// grabbed pixels; the editor then says "The outline was simplified to fit 64 corners."
/// </param>
public sealed record MergedOutline(IReadOnlyList<RegionPoint> Points, bool WasFullySimplified);

/// <summary>
/// Stitches a wand grab into an existing region's outline so that hand-placed corners on the parts of
/// the outline the grab didn't change survive exactly: same coordinates, same order.
/// </summary>
public static class OutlineMerge
{
    private const double StartTolerancePx = 1;
    private const double ToleranceGrowth = 1.5;
    private const int ZoneMarginPx = 2;
    private const double EdgeSampleStepPx = 0.5;

    /// <summary>
    /// The outline of <paramref name="newPiece"/>, a piece that descends from the region outlined by
    /// <paramref name="oldPoints"/> and rasterized as <paramref name="oldMask"/>.
    /// </summary>
    /// <remarks>
    /// The changed zone is where the masks differ, grown by <paramref name="closingRadius"/> + 2 px.
    /// Old corners outside it are kept exactly and in their original cyclic order (the result keeps the
    /// old outline's winding direction), except a run of such corners none of which lies within that
    /// distance of <paramref name="newPiece"/>: it belongs to a part the grab cut away. Between two
    /// consecutive kept corners, if any old corner or the edge between them lies in the zone, that stretch
    /// is replaced by the new piece's traced boundary from the trace point closest to the first kept
    /// corner to the one closest to the second, walked clockwise like the trace. New stretches are
    /// simplified with a rising tolerance until the outline fits <paramref name="maxPoints"/>. The whole
    /// trace is re-simplified instead (with <see cref="MergedOutline.WasFullySimplified"/> set) when the
    /// kept corners plus one corner per new stretch exceed the budget or the stitched outline is not
    /// simple. When no old corner is kept there is nothing to lose, so the trace is simplified without
    /// that flag.
    /// </remarks>
    /// <exception cref="ArgumentException">The masks differ in size, or <paramref name="newPiece"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Fewer than 3 old corners, a negative closing radius, or <paramref name="maxPoints"/> below 3.
    /// </exception>
    public static MergedOutline Merge(IReadOnlyList<RegionPoint> oldPoints, PixelMask oldMask, PixelMask newPiece, int closingRadius, int maxPoints)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(oldPoints.Count, RegionGeometry.MinPoints, nameof(oldPoints));
        ArgumentOutOfRangeException.ThrowIfNegative(closingRadius);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPoints, RegionGeometry.MinPoints);
        if (newPiece.Count == 0)
        {
            throw new ArgumentException("The new piece has no pixels.", nameof(newPiece));
        }

        var changed = oldMask.Xor(newPiece);
        if (changed.Count == 0)
        {
            return new MergedOutline([.. oldPoints], WasFullySimplified: false);
        }

        var width = newPiece.Width;
        var height = newPiece.Height;
        var zoneRadius = closingRadius + ZoneMarginPx;
        var zone = ChangedZone.Around(changed, zoneRadius);
        var trace = OutlineTracer.Trace(newPiece);

        // The trace runs clockwise, so stitching walks a clockwise copy of the old outline; a
        // counter-clockwise result is reversed back at the end, which keeps the old cyclic order.
        var isClockwise = SignedArea(oldPoints) >= 0;
        var corners = new RegionPoint[oldPoints.Count];
        for (var i = 0; i < corners.Length; i++)
        {
            corners[i] = oldPoints[isClockwise ? i : corners.Length - 1 - i];
        }

        var keptIndices = KeptCorners(corners, zone, newPiece, zoneRadius);
        if (keptIndices.Count == 0)
        {
            return new MergedOutline(OutlineTracer.Simplify(trace, maxPoints, StartTolerancePx, width, height), WasFullySimplified: false);
        }

        var runs = FindRuns(corners, keptIndices, zone, trace);
        var replacedCount = runs.Count(static run => run is not null);
        var span = runs.Sum(static run => run?.Span ?? 0);
        // No replaced stretch means the change never reached the old outline (the old mask was not this
        // outline's raster); stretches covering more than one lap of the trace means the kept corners
        // don't follow the trace in order. Either way the corners can't be stitched in.
        if (replacedCount == 0 || keptIndices.Count + replacedCount > maxPoints || span > trace.Count)
        {
            return FullySimplified(trace, maxPoints, width, height);
        }

        // Each stretch keeps at most one corner once the tolerance passes its largest deviation, and the
        // check above leaves room for that, so this ends. Raising it further just to dodge a touch would
        // flatten real detail (a one-pixel neck in the new piece touches itself at any fine tolerance).
        for (var tolerance = StartTolerancePx; ; tolerance *= ToleranceGrowth)
        {
            var outline = Stitch(corners, keptIndices, runs, tolerance);
            if (outline.Count > maxPoints)
            {
                continue;
            }
            if (!OutlineTracer.IsSimple(outline))
            {
                return FullySimplified(trace, maxPoints, width, height);
            }
            if (!isClockwise)
            {
                outline.Reverse();
            }
            return new MergedOutline(outline, WasFullySimplified: false);
        }
    }

    // The kept corners in order, each followed by its new stretch simplified at `tolerancePx`.
    private static List<RegionPoint> Stitch(RegionPoint[] corners, List<int> keptIndices, List<Run?> runs, double tolerancePx)
    {
        var outline = new List<RegionPoint>();
        for (var j = 0; j < keptIndices.Count; j++)
        {
            outline.Add(corners[keptIndices[j]]);
            if (runs[j] is { } run)
            {
                outline.AddRange(KeepFarPoints(run.Pixels, tolerancePx).Select(index => run.Points[index]));
            }
        }
        return outline;
    }

    // Corners outside the changed zone, in ring order. A group of consecutive such corners is kept only
    // when one of them lies near the new piece: a thin spike rasterizes to no pixels, so when a removal
    // splits the region the tips of the dropped part's spikes never enter the zone, yet they belong to
    // the dropped part.
    private static List<int> KeptCorners(RegionPoint[] corners, ChangedZone zone, PixelMask newPiece, int nearRadius)
    {
        var n = corners.Length;
        var isOutside = corners.Select(corner => !zone.Contains(corner)).ToArray();
        if (isOutside.All(static outside => outside))
        {
            return [.. Enumerable.Range(0, n)];
        }

        var isKept = new bool[n];
        // Start just after a corner in the zone so no group wraps around the end of the array.
        var start = (Array.IndexOf(isOutside, false) + 1) % n;
        var group = new List<int>();
        for (var step = 0; step <= n; step++)
        {
            var i = (start + step) % n;
            if (step < n && isOutside[i])
            {
                group.Add(i);
                continue;
            }
            if (group.Any(index => IsNear(newPiece, corners[index], nearRadius)))
            {
                group.ForEach(index => isKept[index] = true);
            }
            group.Clear();
        }
        return [.. Enumerable.Range(0, n).Where(i => isKept[i])];
    }

    private static MergedOutline FullySimplified(IReadOnlyList<RegionPoint> trace, int maxPoints, int width, int height) =>
        new(OutlineTracer.Simplify(trace, maxPoints, StartTolerancePx, width, height), WasFullySimplified: true);

    // For each kept corner, the new stretch that replaces the old outline up to the next kept corner,
    // or null when that part of the old outline stays.
    private static List<Run?> FindRuns(RegionPoint[] corners, List<int> keptIndices, ChangedZone zone, IReadOnlyList<RegionPoint> trace)
    {
        var runs = new List<Run?>();
        for (var j = 0; j < keptIndices.Count; j++)
        {
            var from = keptIndices[j];
            var to = keptIndices[(j + 1) % keptIndices.Count];
            var hasCornersBetween = (to - from + corners.Length) % corners.Length != 1;
            var isReplaced = hasCornersBetween || EdgeTouchesZone(zone, corners[from], corners[to]);
            runs.Add(isReplaced ? StretchBetween(corners[from], corners[to], isOnlyKeptCorner: keptIndices.Count == 1, trace, zone.Width, zone.Height) : null);
        }
        return runs;
    }

    private static int PixelIndex(double value, int size) => Math.Clamp((int)Math.Floor(value), 0, size - 1);

    // Whether a mask pixel lies within `radius` of the pixel containing the point: the same disc as
    // PixelMask.Dilate, checked at one place instead of over the whole image.
    private static bool IsNear(PixelMask mask, RegionPoint point, int radius)
    {
        var x = PixelIndex(point.X * mask.Width, mask.Width);
        var y = PixelIndex(point.Y * mask.Height, mask.Height);
        for (var dy = -radius; dy <= radius; dy++)
        {
            var half = (int)Math.Floor(Math.Sqrt((radius * radius) - (dy * dy)));
            var row = y + dy;
            if (row < 0 || row >= mask.Height)
            {
                continue;
            }
            for (var column = Math.Max(0, x - half); column <= Math.Min(mask.Width - 1, x + half); column++)
            {
                if (mask[column, row])
                {
                    return true;
                }
            }
        }
        return false;
    }

    // Samples the edge every half work pixel, both ends included.
    private static bool EdgeTouchesZone(ChangedZone zone, RegionPoint a, RegionPoint b)
    {
        var lengthPx = Math.Sqrt(Math.Pow((b.X - a.X) * zone.Width, 2) + Math.Pow((b.Y - a.Y) * zone.Height, 2));
        var steps = Math.Max(1, (int)Math.Ceiling(lengthPx / EdgeSampleStepPx));
        for (var s = 0; s <= steps; s++)
        {
            var t = (double)s / steps;
            if (zone.Contains(new RegionPoint(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t))))
            {
                return true;
            }
        }
        return false;
    }

    // The open polyline kept corner → closest trace point → trace corners in ring order → closest trace
    // point → next kept corner. With a single kept corner the stretch is the whole ring.
    private static Run StretchBetween(RegionPoint start, RegionPoint end, bool isOnlyKeptCorner, IReadOnlyList<RegionPoint> trace, int width, int height)
    {
        var n = trace.Count;
        var from = Locate(trace, start, width, height);
        var to = Locate(trace, end, width, height);
        var span = isOnlyKeptCorner ? n : (to.Along - from.Along + n) % n;

        var points = new List<RegionPoint> { start, from.Point };
        // Trace corner Segment + k lies k − T edges past the start position.
        for (var k = 1; k - from.T < span; k++)
        {
            points.Add(trace[(from.Segment + k) % n]);
        }
        points.Add(to.Point);
        points.Add(end);

        var pixels = points.Select(p => (p.X * width, p.Y * height)).ToArray();
        return new Run(points, pixels, span);
    }

    // The closest point on the trace's edges: the edge index, how far along it (0-1), and the point.
    private static TracePosition Locate(IReadOnlyList<RegionPoint> trace, RegionPoint target, int width, int height)
    {
        var p = (X: target.X * width, Y: target.Y * height);
        var best = new TracePosition(0, 0, trace[0]);
        var bestDistance = double.PositiveInfinity;
        for (var i = 0; i < trace.Count; i++)
        {
            var a = trace[i];
            var b = trace[(i + 1) % trace.Count];
            var ax = a.X * width;
            var ay = a.Y * height;
            var dx = (b.X * width) - ax;
            var dy = (b.Y * height) - ay;
            var lengthSquared = (dx * dx) + (dy * dy);
            var t = lengthSquared == 0 ? 0 : Math.Clamp((((p.X - ax) * dx) + ((p.Y - ay) * dy)) / lengthSquared, 0, 1);
            var cx = ax + (t * dx) - p.X;
            var cy = ay + (t * dy) - p.Y;
            var distance = (cx * cx) + (cy * cy);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = new TracePosition(i, t, new RegionPoint(a.X + (t * (b.X - a.X)), a.Y + (t * (b.Y - a.Y))));
            }
        }
        return best;
    }

    // Douglas–Peucker on an open polyline with both ends fixed; returns the kept interior indices in
    // order. The farthest point is always kept when it is off the chord by more than the starting
    // tolerance, so a real bulge keeps at least its tip however hard the stretch is simplified.
    private static List<int> KeepFarPoints((double X, double Y)[] pixels, double tolerance)
    {
        var kept = new bool[pixels.Length];
        var stack = new Stack<(int From, int To)>();
        stack.Push((0, pixels.Length - 1));
        var isFirstSplit = true;
        while (stack.Count > 0)
        {
            var (from, to) = stack.Pop();
            var threshold = isFirstSplit ? StartTolerancePx : tolerance;
            isFirstSplit = false;
            if (to - from < 2)
            {
                continue;
            }
            var farthest = -1;
            var farthestDistance = threshold;
            for (var i = from + 1; i < to; i++)
            {
                var distance = DistanceToSegment(pixels[i], pixels[from], pixels[to]);
                if (distance > farthestDistance)
                {
                    farthest = i;
                    farthestDistance = distance;
                }
            }
            if (farthest < 0)
            {
                continue;
            }
            kept[farthest] = true;
            stack.Push((from, farthest));
            stack.Push((farthest, to));
        }

        var indices = new List<int>();
        for (var i = 1; i < pixels.Length - 1; i++)
        {
            if (kept[i])
            {
                indices.Add(i);
            }
        }
        return indices;
    }

    private static double DistanceToSegment((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthSquared = (dx * dx) + (dy * dy);
        var t = lengthSquared == 0 ? 0 : Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / lengthSquared, 0, 1);
        var cx = a.X + (t * dx) - p.X;
        var cy = a.Y + (t * dy) - p.Y;
        return Math.Sqrt((cx * cx) + (cy * cy));
    }

    // Shoelace area; positive means clockwise on screen (y down).
    private static double SignedArea(IReadOnlyList<RegionPoint> polygon)
    {
        var sum = 0.0;
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            sum += (a.X * b.Y) - (b.X * a.Y);
        }
        return sum / 2;
    }

    // Where the masks differ, grown by a disc. A grab usually changes a small part of a large image, so
    // only the difference's bounding box plus the radius is dilated; nothing outside it can be in the zone.
    private sealed class ChangedZone
    {
        private readonly PixelMask _grown;
        private readonly int _left;
        private readonly int _top;

        private ChangedZone(PixelMask grown, int left, int top, int width, int height)
        {
            _grown = grown;
            _left = left;
            _top = top;
            Width = width;
            Height = height;
        }

        // The whole image's size in pixels.
        public int Width { get; }

        public int Height { get; }

        // `changed` must have at least one pixel.
        public static ChangedZone Around(PixelMask changed, int radius)
        {
            var (left, top, right, bottom) = (changed.Width, changed.Height, -1, -1);
            for (var y = 0; y < changed.Height; y++)
            {
                for (var x = 0; x < changed.Width; x++)
                {
                    if (changed[x, y])
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                        top = Math.Min(top, y);
                        bottom = Math.Max(bottom, y);
                    }
                }
            }
            left = Math.Max(0, left - radius);
            top = Math.Max(0, top - radius);
            right = Math.Min(changed.Width - 1, right + radius);
            bottom = Math.Min(changed.Height - 1, bottom + radius);

            var window = new PixelMask(right - left + 1, bottom - top + 1);
            for (var y = 0; y < window.Height; y++)
            {
                for (var x = 0; x < window.Width; x++)
                {
                    window[x, y] = changed[left + x, top + y];
                }
            }
            return new ChangedZone(window.Dilate(radius), left, top, changed.Width, changed.Height);
        }

        // Whether the pixel containing the point (clamped to the image) is in the zone.
        public bool Contains(RegionPoint point)
        {
            var x = PixelIndex(point.X * Width, Width) - _left;
            var y = PixelIndex(point.Y * Height, Height) - _top;
            return x >= 0 && y >= 0 && x < _grown.Width && y < _grown.Height && _grown[x, y];
        }
    }

    // A position on the trace ring: edge `Segment` (from trace[Segment] to the next corner), `T` of the way along.
    private readonly record struct TracePosition(int Segment, double T, RegionPoint Point)
    {
        public double Along => Segment + T;
    }

    // A new stretch: its polyline in normalized coordinates and in work pixels, and how many trace edges it covers.
    private sealed record Run(List<RegionPoint> Points, (double X, double Y)[] Pixels, double Span);
}
