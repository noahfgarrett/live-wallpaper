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

    /// <summary>The pixels row by row (0 or 1 per byte), <see cref="Width"/> * <see cref="Height"/> long. Valid until the mask next changes.</summary>
    public ReadOnlySpan<byte> Bits => _bits;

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

    /// <summary>Adds the pixels <paramref name="from"/> (inclusive) to <paramref name="to"/> (exclusive) on row <paramref name="y"/>, none of which may be set yet.</summary>
    internal void SetRun(int y, int from, int to)
    {
        _bits.AsSpan((y * Width) + from, to - from).Fill(1);
        _count += to - from;
    }

    /// <summary>The smallest rectangle holding every set pixel, or null when the mask is empty.</summary>
    internal PixelRect? Bounds()
    {
        if (_count == 0)
        {
            return null;
        }
        var bits = _bits.AsSpan();
        var top = bits.IndexOfAnyExcept((byte)0) / Width;
        var bottom = (bits.LastIndexOfAnyExcept((byte)0) / Width) + 1;
        var left = Width;
        var right = 0;
        for (var y = top; y < bottom; y++)
        {
            var row = bits.Slice(y * Width, Width);
            var first = row.IndexOfAnyExcept((byte)0);
            if (first >= 0)
            {
                left = Math.Min(left, first);
                right = Math.Max(right, row.LastIndexOfAnyExcept((byte)0) + 1);
            }
        }
        return new PixelRect(left, top, right, bottom);
    }

    /// <summary>The first set pixel in raster order (top row first, then left to right), or null when the mask is empty.</summary>
    internal (int X, int Y)? FirstSet()
    {
        var index = _bits.AsSpan().IndexOfAnyExcept((byte)0);
        return index < 0 ? null : (index % Width, index / Width);
    }

    /// <summary>How many pixels the two masks share.</summary>
    internal int CountShared(PixelMask other)
    {
        RequireSameSize(other);
        var shared = 0;
        for (var i = 0; i < _bits.Length; i++)
        {
            shared += _bits[i] & other._bits[i];
        }
        return shared;
    }

    /// <summary>
    /// A <paramref name="window"/>-sized mask holding the pixels of <paramref name="source"/> that fall inside the
    /// window, where the source's top-left pixel sits at (<paramref name="sourceLeft"/>, <paramref name="sourceTop"/>)
    /// on the grid the window is given on.
    /// </summary>
    internal static PixelMask Placed(PixelMask source, int sourceLeft, int sourceTop, PixelRect window)
    {
        var placed = new PixelMask(window.Right - window.Left, window.Bottom - window.Top);
        var left = Math.Max(sourceLeft, window.Left);
        var right = Math.Min(sourceLeft + source.Width, window.Right);
        var top = Math.Max(sourceTop, window.Top);
        var bottom = Math.Min(sourceTop + source.Height, window.Bottom);
        if (left >= right || top >= bottom)
        {
            return placed;
        }
        var rowLength = right - left;
        var count = 0;
        for (var y = top; y < bottom; y++)
        {
            var from = source._bits.AsSpan(((y - sourceTop) * source.Width) + left - sourceLeft, rowLength);
            from.CopyTo(placed._bits.AsSpan(((y - window.Top) * placed.Width) + left - window.Left, rowLength));
            count += from.Count((byte)1);
        }
        placed._count = count;
        return placed;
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
        var stack = new Stack<int>();
        var pieces = new List<(PixelMask Piece, int Start)>();
        var nextLabel = 0;

        for (var start = 0; start < _bits.Length; start++)
        {
            if (_bits[start] == 0 || labels[start] != 0)
            {
                continue;
            }

            nextLabel++;
            var (size, left, top, right, bottom) = LabelComponent(start, nextLabel, labels, stack);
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

    // Labels the 8-connected component through `start` by scanline fill: each popped seed labels its whole row
    // run, then queues one seed per unlabelled run touching it (corners included) on the rows above and below.
    private (int Size, int Left, int Top, int Right, int Bottom) LabelComponent(int start, int label, int[] labels, Stack<int> stack)
    {
        var size = 0;
        var left = Width;
        var top = Height;
        var right = -1;
        var bottom = -1;
        stack.Push(start);

        while (stack.Count > 0)
        {
            var index = stack.Pop();
            if (labels[index] != 0)
            {
                continue;
            }
            var y = index / Width;
            var rowStart = y * Width;
            var runLeft = index - rowStart;
            while (runLeft > 0 && IsUnlabelled(rowStart + runLeft - 1, labels))
            {
                runLeft--;
            }
            var runRight = index - rowStart + 1;
            while (runRight < Width && IsUnlabelled(rowStart + runRight, labels))
            {
                runRight++;
            }
            labels.AsSpan(rowStart + runLeft, runRight - runLeft).Fill(label);
            size += runRight - runLeft;
            left = Math.Min(left, runLeft);
            right = Math.Max(right, runRight - 1);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);

            var touchLeft = Math.Max(0, runLeft - 1);
            var touchRight = Math.Min(Width, runRight + 1);
            for (var ny = y - 1; ny <= y + 1; ny += 2)
            {
                if (ny < 0 || ny >= Height)
                {
                    continue;
                }
                var isInRun = false;
                for (var nx = touchLeft; nx < touchRight; nx++)
                {
                    var isUnlabelled = IsUnlabelled((ny * Width) + nx, labels);
                    if (isUnlabelled && !isInRun)
                    {
                        stack.Push((ny * Width) + nx);
                    }
                    isInRun = isUnlabelled;
                }
            }
        }
        return (size, left, top, right, bottom);
    }

    private bool IsUnlabelled(int index, int[] labels) => _bits[index] != 0 && labels[index] == 0;

    // Floods the background (everything not in this component) from the bounding box's border, 4-connected
    // because the component itself is 8-connected, by scanline fill. Whatever the flood misses is the piece plus its holes.
    private PixelMask FilledPiece(int[] labels, int label, int left, int top, int right, int bottom)
    {
        var boxWidth = right - left + 1;
        var boxHeight = bottom - top + 1;
        var paddedWidth = boxWidth + 2;
        var paddedHeight = boxHeight + 2;
        var outside = new bool[paddedWidth * paddedHeight];
        var stack = new Stack<int>();
        stack.Push(0);

        while (stack.Count > 0)
        {
            var index = stack.Pop();
            if (!IsOpen(index))
            {
                continue;
            }
            var py = index / paddedWidth;
            var rowStart = py * paddedWidth;
            var runLeft = index - rowStart;
            while (runLeft > 0 && IsOpen(rowStart + runLeft - 1))
            {
                runLeft--;
            }
            var runRight = index - rowStart + 1;
            while (runRight < paddedWidth && IsOpen(rowStart + runRight))
            {
                runRight++;
            }
            outside.AsSpan(rowStart + runLeft, runRight - runLeft).Fill(true);

            for (var ny = py - 1; ny <= py + 1; ny += 2)
            {
                if (ny < 0 || ny >= paddedHeight)
                {
                    continue;
                }
                var isInRun = false;
                for (var nx = runLeft; nx < runRight; nx++)
                {
                    var isOpen = IsOpen((ny * paddedWidth) + nx);
                    if (isOpen && !isInRun)
                    {
                        stack.Push((ny * paddedWidth) + nx);
                    }
                    isInRun = isOpen;
                }
            }
        }

        var piece = new PixelMask(Width, Height);
        var count = 0;
        for (var py = 1; py <= boxHeight; py++)
        {
            var row = ((top + py - 1) * Width) + left;
            for (var px = 1; px <= boxWidth; px++)
            {
                if (!outside[(py * paddedWidth) + px])
                {
                    piece._bits[row + px - 1] = 1;
                    count++;
                }
            }
        }
        piece._count = count;
        return piece;

        // Background not reached yet: outside the box, or in it but not this component.
        bool IsOpen(int paddedIndex)
        {
            if (outside[paddedIndex])
            {
                return false;
            }
            var px = paddedIndex % paddedWidth;
            var py = paddedIndex / paddedWidth;
            var isInBox = px >= 1 && py >= 1 && px <= boxWidth && py <= boxHeight;
            return !isInBox || labels[((top + py - 1) * Width) + left + px - 1] != label;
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

        // A summed-area table makes "how many set in this rectangle" an O(1) lookup.
        var stride = Width + 1;
        var table = new int[stride * (Height + 1)];
        for (var y = 0; y < Height; y++)
        {
            var rowSum = 0;
            for (var x = 0; x < Width; x++)
            {
                rowSum += _bits[(y * Width) + x];
                table[((y + 1) * stride) + x + 1] = table[(y * stride) + x + 1] + rowSum;
            }
        }

        var result = new PixelMask(Width, Height);
        var count = 0;
        for (var y = 0; y < Height; y++)
        {
            var top = Math.Max(0, y - radius);
            var bottom = Math.Min(Height - 1, y + radius);
            var isSquareRowsInside = y - radius >= 0 && y + radius < Height;
            for (var x = 0; x < Width; x++)
            {
                if (SquareDecides(table, stride, radius, x, y, top, bottom, isSquareRowsInside, isDilate, isOutsideSet) is { } decided
                    ? decided
                    : DiscHolds(table, stride, halfWidths, radius, x, y, isDilate, isOutsideSet))
                {
                    result._bits[(y * Width) + x] = 1;
                    count++;
                }
            }
        }
        result._count = count;
        return result;
    }

    // The disc fits in the (2r + 1)² square around the pixel and contains the pixel itself and the square's four
    // edge midpoints, so the pixel and the square often settle the answer without walking the disc's rows:
    // dilate is true when the pixel is set and false when the square is empty; erode is false when the pixel is
    // empty (or, with the border counting as empty, when the square leaves the grid) and true when the square,
    // clipped to the grid, is full. Null when only the disc can tell.
    private bool? SquareDecides(int[] table, int stride, int radius, int x, int y, int top, int bottom, bool isSquareRowsInside, bool isDilate, bool isOutsideSet)
    {
        var isSet = _bits[(y * Width) + x] != 0;
        if (isDilate == isSet)
        {
            return isSet;
        }
        if (!isDilate && !isOutsideSet && (!isSquareRowsInside || x - radius < 0 || x + radius >= Width))
        {
            return false;
        }
        var left = Math.Max(0, x - radius);
        var right = Math.Min(Width - 1, x + radius);
        var inSquare = table[((bottom + 1) * stride) + right + 1] - table[(top * stride) + right + 1]
            - table[((bottom + 1) * stride) + left] + table[(top * stride) + left];
        if (isDilate)
        {
            return inSquare == 0 ? false : null;
        }
        return inSquare == (right - left + 1) * (bottom - top + 1) ? true : null;
    }

    // Dilate: some pixel under the disc is set. Erode: every cell of the disc is set; cells outside the grid count as empty, or as set when isOutsideSet.
    private bool DiscHolds(int[] table, int stride, int[] halfWidths, int radius, int x, int y, bool isDilate, bool isOutsideSet)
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
                if (isRowInside && SetInRow(table, stride, sy, Math.Max(0, from), Math.Min(Width - 1, to)) > 0)
                {
                    return true;
                }
            }
            else if (isOutsideSet)
            {
                var clampedFrom = Math.Max(0, from);
                var clampedTo = Math.Min(Width - 1, to);
                if (isRowInside && SetInRow(table, stride, sy, clampedFrom, clampedTo) != (clampedTo - clampedFrom + 1))
                {
                    return false;
                }
            }
            else if (!isRowInside || from < 0 || to >= Width || SetInRow(table, stride, sy, from, to) != (to - from + 1))
            {
                return false;
            }
        }
        return !isDilate;
    }

    private static int SetInRow(int[] table, int stride, int row, int from, int to) =>
        from > to
            ? 0
            : table[((row + 1) * stride) + to + 1] - table[(row * stride) + to + 1] - table[((row + 1) * stride) + from] + table[(row * stride) + from];

    private void RequireSameSize(PixelMask other)
    {
        if (other.Width != Width || other.Height != Height)
        {
            throw new ArgumentException("Masks must have the same size.", nameof(other));
        }
    }
}
