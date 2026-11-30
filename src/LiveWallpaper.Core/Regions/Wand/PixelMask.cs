namespace LiveWallpaper.Core.Regions.Wand;

/// <summary>A set of pixels on a fixed grid, stored one byte per pixel (0 or 1).</summary>
public sealed class PixelMask
{
    private readonly byte[] _bits;
    private int _count;

    /// <summary>Creates an empty mask.</summary>
    public PixelMask(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        Width = width;
        Height = height;
        _bits = new byte[width * height];
    }

    /// <summary>Grid width in pixels.</summary>
    public int Width { get; }

    /// <summary>Grid height in pixels.</summary>
    public int Height { get; }

    /// <summary>The number of set pixels.</summary>
    public int Count => _count;

    /// <summary>Whether the pixel is in the mask.</summary>
    public bool this[int x, int y]
    {
        get => _bits[(y * Width) + x] != 0;
        set
        {
            var index = (y * Width) + x;
            var wasSet = _bits[index] != 0;
            if (wasSet == value)
            {
                return;
            }
            _bits[index] = value ? (byte)1 : (byte)0;
            _count += value ? 1 : -1;
        }
    }

    /// <summary>
    /// Fills a polygon given in normalized (0-1) coordinates: a pixel is in when its centre
    /// ((x + 0.5) / width, (y + 0.5) / height) is inside by the nonzero winding rule.
    /// </summary>
    public static PixelMask Rasterize(IReadOnlyList<RegionPoint> polygon, int width, int height)
    {
        var mask = new PixelMask(width, height);
        if (polygon.Count < 3 || width == 0 || height == 0)
        {
            return mask;
        }

        var crossings = new List<(double X, int Direction)>();
        for (var y = 0; y < height; y++)
        {
            var centreY = y + 0.5;
            crossings.Clear();
            for (var i = 0; i < polygon.Count; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Count];
                var ay = a.Y * height;
                var by = b.Y * height;
                if ((ay <= centreY) == (by <= centreY))
                {
                    continue;
                }
                var ax = a.X * width;
                var bx = b.X * width;
                crossings.Add((ax + ((centreY - ay) / (by - ay) * (bx - ax)), by > ay ? 1 : -1));
            }
            crossings.Sort(static (p, q) => p.X.CompareTo(q.X));

            var winding = 0;
            for (var i = 0; i < crossings.Count - 1; i++)
            {
                winding += crossings[i].Direction;
                if (winding == 0)
                {
                    continue;
                }
                var from = Math.Max(0, (int)Math.Ceiling(crossings[i].X - 0.5));
                var to = Math.Min(width, (int)Math.Ceiling(crossings[i + 1].X - 0.5));
                for (var x = from; x < to; x++)
                {
                    mask[x, y] = true;
                }
            }
        }
        return mask;
    }

    /// <summary>An independent copy.</summary>
    public PixelMask Clone()
    {
        var copy = new PixelMask(Width, Height);
        _bits.CopyTo(copy._bits, 0);
        copy._count = _count;
        return copy;
    }

    /// <summary>Adds every pixel of <paramref name="other"/>.</summary>
    public void UnionWith(PixelMask other)
    {
        RequireSameSize(other);
        var count = 0;
        for (var i = 0; i < _bits.Length; i++)
        {
            _bits[i] = (byte)(_bits[i] | other._bits[i]);
            count += _bits[i];
        }
        _count = count;
    }

    /// <summary>Removes every pixel of <paramref name="other"/>.</summary>
    public void ExceptWith(PixelMask other)
    {
        RequireSameSize(other);
        var count = 0;
        for (var i = 0; i < _bits.Length; i++)
        {
            _bits[i] = (byte)(_bits[i] & ~other._bits[i]);
            count += _bits[i];
        }
        _count = count;
    }

    /// <summary>Pixels that are in exactly one of the two masks.</summary>
    public PixelMask Xor(PixelMask other)
    {
        RequireSameSize(other);
        var result = new PixelMask(Width, Height);
        var count = 0;
        for (var i = 0; i < _bits.Length; i++)
        {
            result._bits[i] = (byte)(_bits[i] ^ other._bits[i]);
            count += result._bits[i];
        }
        result._count = count;
        return result;
    }

    /// <summary>Whether the two masks share at least one pixel.</summary>
    public bool Overlaps(PixelMask other)
    {
        RequireSameSize(other);
        for (var i = 0; i < _bits.Length; i++)
        {
            if ((_bits[i] & other._bits[i]) != 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Grows the mask by a disc of the given radius.</summary>
    public PixelMask Dilate(int radius) => Morph(radius, isDilate: true, isOutsideSet: false);

    /// <summary>Shrinks the mask by a disc of the given radius; the image border counts as empty.</summary>
    public PixelMask Erode(int radius) => Morph(radius, isDilate: false, isOutsideSet: false);

    /// <summary>
    /// Dilate then erode with the same disc: bridges gaps narrower than twice the radius.
    /// The image border does not erode, so the result always contains the original mask.
    /// </summary>
    public PixelMask Close(int radius) => Dilate(radius).Morph(radius, isDilate: false, isOutsideSet: true);

    /// <summary>
    /// The 8-connected components with at least <paramref name="minPixels"/> pixels, each with its
    /// holes filled, largest first. A hole is background not reachable from outside the component.
    /// </summary>
    public IReadOnlyList<PixelMask> Pieces(int minPixels)
    {
        var labels = new int[_bits.Length];
        var queue = new int[_bits.Length];
        var pieces = new List<(PixelMask Piece, int Start)>();
        var nextLabel = 0;

        for (var start = 0; start < _bits.Length; start++)
        {
            if (_bits[start] == 0 || labels[start] != 0)
            {
                continue;
            }

            nextLabel++;
            var (size, left, top, right, bottom) = LabelComponent(start, nextLabel, labels, queue);
            if (size >= minPixels)
            {
                pieces.Add((FilledPiece(labels, nextLabel, left, top, right, bottom), start));
            }
        }

        // A component inside another's hole is already part of that larger filled piece.
        var kept = new List<(PixelMask Piece, int Start)>();
        foreach (var candidate in pieces.OrderByDescending(static p => p.Piece.Count))
        {
            if (!kept.Any(k => k.Piece._bits[candidate.Start] != 0))
            {
                kept.Add(candidate);
            }
        }
        return [.. kept.Select(static k => k.Piece)];
    }

    private (int Size, int Left, int Top, int Right, int Bottom) LabelComponent(int start, int label, int[] labels, int[] queue)
    {
        var head = 0;
        var tail = 0;
        queue[tail++] = start;
        labels[start] = label;
        var left = Width;
        var top = Height;
        var right = -1;
        var bottom = -1;

        while (head < tail)
        {
            var index = queue[head++];
            var x = index % Width;
            var y = index / Width;
            left = Math.Min(left, x);
            right = Math.Max(right, x);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);

            for (var ny = Math.Max(0, y - 1); ny <= Math.Min(Height - 1, y + 1); ny++)
            {
                for (var nx = Math.Max(0, x - 1); nx <= Math.Min(Width - 1, x + 1); nx++)
                {
                    var neighbour = (ny * Width) + nx;
                    if (_bits[neighbour] != 0 && labels[neighbour] == 0)
                    {
                        labels[neighbour] = label;
                        queue[tail++] = neighbour;
                    }
                }
            }
        }
        return (tail, left, top, right, bottom);
    }

    // Floods the background (everything not in this component) from the bounding box's border,
    // 4-connected because the component itself is 8-connected. Whatever the flood misses is the piece plus its holes.
    private PixelMask FilledPiece(int[] labels, int label, int left, int top, int right, int bottom)
    {
        var boxWidth = right - left + 1;
        var boxHeight = bottom - top + 1;
        var paddedWidth = boxWidth + 2;
        var paddedHeight = boxHeight + 2;
        var outside = new bool[paddedWidth * paddedHeight];
        var stack = new Stack<int>();
        outside[0] = true;
        stack.Push(0);

        while (stack.Count > 0)
        {
            var index = stack.Pop();
            var px = index % paddedWidth;
            var py = index / paddedWidth;
            TryVisit(px - 1, py);
            TryVisit(px + 1, py);
            TryVisit(px, py - 1);
            TryVisit(px, py + 1);
        }

        var piece = new PixelMask(Width, Height);
        for (var py = 1; py <= boxHeight; py++)
        {
            for (var px = 1; px <= boxWidth; px++)
            {
                if (!outside[(py * paddedWidth) + px])
                {
                    piece[left + px - 1, top + py - 1] = true;
                }
            }
        }
        return piece;

        void TryVisit(int px, int py)
        {
            if (px < 0 || py < 0 || px >= paddedWidth || py >= paddedHeight)
            {
                return;
            }
            var paddedIndex = (py * paddedWidth) + px;
            if (outside[paddedIndex])
            {
                return;
            }
            var inBox = px >= 1 && py >= 1 && px <= boxWidth && py <= boxHeight;
            if (inBox && labels[((top + py - 1) * Width) + left + px - 1] == label)
            {
                return;
            }
            outside[paddedIndex] = true;
            stack.Push(paddedIndex);
        }
    }

    private PixelMask Morph(int radius, bool isDilate, bool isOutsideSet)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        if (radius == 0 || Width == 0 || Height == 0)
        {
            return Clone();
        }

        // Disc half-width for each row offset: exact, unlike two separable box passes.
        var halfWidths = new int[(radius * 2) + 1];
        for (var dy = -radius; dy <= radius; dy++)
        {
            halfWidths[dy + radius] = (int)Math.Floor(Math.Sqrt((radius * radius) - (dy * dy)));
        }

        // Per-row prefix sums make "any / all set in x-h..x+h" an O(1) lookup.
        var stride = Width + 1;
        var prefix = new int[stride * Height];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                prefix[(y * stride) + x + 1] = prefix[(y * stride) + x] + _bits[(y * Width) + x];
            }
        }

        var result = new PixelMask(Width, Height);
        var count = 0;
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                if (DiscHolds(prefix, stride, halfWidths, radius, x, y, isDilate, isOutsideSet))
                {
                    result._bits[(y * Width) + x] = 1;
                    count++;
                }
            }
        }
        result._count = count;
        return result;
    }

    // Dilate: some pixel under the disc is set. Erode: every cell of the disc is set; cells outside the grid count as empty, or as set when isOutsideSet.
    private bool DiscHolds(int[] prefix, int stride, int[] halfWidths, int radius, int x, int y, bool isDilate, bool isOutsideSet)
    {
        for (var dy = -radius; dy <= radius; dy++)
        {
            var sy = y + dy;
            var half = halfWidths[dy + radius];
            var from = x - half;
            var to = x + half;
            var isRowInside = sy >= 0 && sy < Height;

            if (isDilate)
            {
                if (isRowInside && SetInRow(prefix, stride, sy, Math.Max(0, from), Math.Min(Width - 1, to)) > 0)
                {
                    return true;
                }
            }
            else if (isOutsideSet)
            {
                var clampedFrom = Math.Max(0, from);
                var clampedTo = Math.Min(Width - 1, to);
                if (isRowInside && SetInRow(prefix, stride, sy, clampedFrom, clampedTo) != (clampedTo - clampedFrom + 1))
                {
                    return false;
                }
            }
            else if (!isRowInside || from < 0 || to >= Width || SetInRow(prefix, stride, sy, from, to) != (to - from + 1))
            {
                return false;
            }
        }
        return !isDilate;
    }

    private static int SetInRow(int[] prefix, int stride, int row, int from, int to) =>
        from > to ? 0 : prefix[(row * stride) + to + 1] - prefix[(row * stride) + from];

    private void RequireSameSize(PixelMask other)
    {
        if (other.Width != Width || other.Height != Height)
        {
            throw new ArgumentException("Masks must have the same size.", nameof(other));
        }
    }
}
