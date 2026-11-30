using System.Runtime.CompilerServices;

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
    public static PixelMask Rasterize(IReadOnlyList<RegionPoint> polygon, int width, int height) =>
        Rasterize(polygon, width, height, new PixelRect(0, 0, width, height));

    /// <summary>
    /// <see cref="Rasterize(IReadOnlyList{RegionPoint}, int, int)"/> on a <paramref name="width"/> × <paramref name="height"/>
    /// grid, keeping only the pixels inside <paramref name="window"/>: the result is window-sized, its top-left pixel
    /// being the window's.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static PixelMask Rasterize(IReadOnlyList<RegionPoint> polygon, int width, int height, PixelRect window)
    {
        var mask = new PixelMask(window.Right - window.Left, window.Bottom - window.Top);
        if (polygon.Count < 3 || width == 0 || height == 0 || mask.Width == 0)
        {
            return mask;
        }

        var crossings = new List<(double X, int Direction)>();
        for (var y = window.Top; y < window.Bottom; y++)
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

            var row = mask._bits.AsSpan((y - window.Top) * mask.Width, mask.Width);
            var winding = 0;
            for (var i = 0; i < crossings.Count - 1; i++)
            {
                winding += crossings[i].Direction;
                if (winding == 0)
                {
                    continue;
                }
                var from = Math.Max(window.Left, (int)Math.Ceiling(crossings[i].X - 0.5));
                var to = Math.Min(window.Right, (int)Math.Ceiling(crossings[i + 1].X - 0.5));
                if (from < to)
                {
                    row[(from - window.Left)..(to - window.Left)].Fill(1);
                }
            }
        }
        mask._count = mask._bits.AsSpan().Count((byte)1);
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
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

    /// <summary>Adds the pixels <paramref name="from"/> (inclusive) to <paramref name="to"/> (exclusive) on row <paramref name="y"/>; some may be set already.</summary>
    internal void SetRun(int y, int from, int to)
    {
        var run = _bits.AsSpan((y * Width) + from, to - from);
        _count += run.Count((byte)0);
        run.Fill(1);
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
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public IReadOnlyList<PixelMask> Pieces(int minPixels)
    {
        var labels = new int[_bits.Length];
        // 1 for a set pixel no component has claimed yet; labelling clears it.
        var unlabelled = (byte[])_bits.Clone();
        var stack = new Stack<int>();
        var pieces = new List<(PixelMask Piece, int Start)>();
        var nextLabel = 0;

        // Each component starts at its first pixel in raster order.
        var start = 0;
        while (start < unlabelled.Length)
        {
            var next = unlabelled.AsSpan(start).IndexOf((byte)1);
            if (next < 0)
            {
                break;
            }
            start += next;
            nextLabel++;
            var (size, left, top, right, bottom) = LabelComponent(start, nextLabel, labels, unlabelled, stack);
            if (size >= minPixels)
            {
                pieces.Add((FilledPiece(labels, nextLabel, left, top, right, bottom), start));
            }
            start++;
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
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private (int Size, int Left, int Top, int Right, int Bottom) LabelComponent(int start, int label, int[] labels, byte[] unlabelled, Stack<int> stack)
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
            if (unlabelled[index] == 0)
            {
                continue;
            }
            var y = index / Width;
            var rowStart = y * Width;
            var before = unlabelled.AsSpan(rowStart, index - rowStart).LastIndexOf((byte)0);
            var runLeft = before + 1;
            var after = unlabelled.AsSpan(index, rowStart + Width - index).IndexOf((byte)0);
            var runRight = after < 0 ? Width : index - rowStart + after;
            unlabelled.AsSpan(rowStart + runLeft, runRight - runLeft).Clear();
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
                var touching = unlabelled.AsSpan((ny * Width) + touchLeft, touchRight - touchLeft);
                var offset = 0;
                while (offset < touching.Length)
                {
                    var runStart = touching[offset..].IndexOf((byte)1);
                    if (runStart < 0)
                    {
                        break;
                    }
                    offset += runStart;
                    stack.Push((ny * Width) + touchLeft + offset);
                    var runEnd = touching[offset..].IndexOf((byte)0);
                    if (runEnd < 0)
                    {
                        break;
                    }
                    offset += runEnd;
                }
            }
        }
        return (size, left, top, right, bottom);
    }

    // Floods the background (everything not in this component) from the bounding box's border, 4-connected
    // because the component itself is 8-connected, by scanline fill. Whatever the flood misses is the piece plus its holes.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private PixelMask FilledPiece(int[] labels, int label, int left, int top, int right, int bottom)
    {
        const byte Component = 0;
        const byte Open = 1;
        const byte Reached = 2;

        var boxWidth = right - left + 1;
        var boxHeight = bottom - top + 1;
        var paddedWidth = boxWidth + 2;
        var paddedHeight = boxHeight + 2;
        // The box with a one-pixel border all round: the component's pixels, and background not reached yet.
        var cells = new byte[paddedWidth * paddedHeight];
        cells.AsSpan().Fill(Open);
        for (var py = 1; py <= boxHeight; py++)
        {
            var labelRow = labels.AsSpan(((top + py - 1) * Width) + left, boxWidth);
            var cellRow = cells.AsSpan((py * paddedWidth) + 1, boxWidth);
            for (var px = 0; px < boxWidth; px++)
            {
                if (labelRow[px] == label)
                {
                    cellRow[px] = Component;
                }
            }
        }

        var stack = new Stack<int>();
        stack.Push(0);
        while (stack.Count > 0)
        {
            var index = stack.Pop();
            if (cells[index] != Open)
            {
                continue;
            }
            var py = index / paddedWidth;
            var rowStart = py * paddedWidth;
            var before = cells.AsSpan(rowStart, index - rowStart).LastIndexOfAnyExcept(Open);
            var runLeft = before < 0 ? 0 : before + 1;
            var after = cells.AsSpan(index, rowStart + paddedWidth - index).IndexOfAnyExcept(Open);
            var runRight = after < 0 ? paddedWidth : index - rowStart + after;
            cells.AsSpan(rowStart + runLeft, runRight - runLeft).Fill(Reached);

            for (var ny = py - 1; ny <= py + 1; ny += 2)
            {
                if (ny < 0 || ny >= paddedHeight)
                {
                    continue;
                }
                var touching = cells.AsSpan((ny * paddedWidth) + runLeft, runRight - runLeft);
                var offset = 0;
                while (offset < touching.Length)
                {
                    var runStart = touching[offset..].IndexOf(Open);
                    if (runStart < 0)
                    {
                        break;
                    }
                    offset += runStart;
                    stack.Push((ny * paddedWidth) + runLeft + offset);
                    var runEnd = touching[offset..].IndexOfAnyExcept(Open);
                    if (runEnd < 0)
                    {
                        break;
                    }
                    offset += runEnd;
                }
            }
        }

        var piece = new PixelMask(Width, Height);
        var count = 0;
        for (var py = 1; py <= boxHeight; py++)
        {
            var cellRow = cells.AsSpan((py * paddedWidth) + 1, boxWidth);
            var pieceRow = piece._bits.AsSpan(((top + py - 1) * Width) + left, boxWidth);
            for (var px = 0; px < boxWidth; px++)
            {
                if (cellRow[px] != Reached)
                {
                    pieceRow[px] = 1;
                    count++;
                }
            }
        }
        piece._count = count;
        return piece;
    }

    /// <summary>
    /// Where two pixels touch only at a corner, adds one of the other two pixels of that 2 × 2 block: the top-right
    /// one for a top-left/bottom-right pair, else the top-left one. Blocks are visited row by row, left to right,
    /// each seeing the pixels added before it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void JoinDiagonalContacts()
    {
        for (var y = 0; y < Height - 1; y++)
        {
            var upper = _bits.AsSpan(y * Width, Width);
            var lower = _bits.AsSpan((y + 1) * Width, Width);
            for (var x = 0; x < Width - 1; x++)
            {
                var topLeft = upper[x];
                var topRight = upper[x + 1];
                var bottomLeft = lower[x];
                var bottomRight = lower[x + 1];
                if (topLeft != 0 && bottomRight != 0 && topRight == 0 && bottomLeft == 0)
                {
                    upper[x + 1] = 1;
                    _count++;
                }
                else if (topRight != 0 && bottomLeft != 0 && topLeft == 0 && bottomRight == 0)
                {
                    upper[x] = 1;
                    _count++;
                }
            }
        }
    }

    /// <summary>Keeps only the pixels <paramref name="other"/> also has.</summary>
    internal void IntersectWith(PixelMask other)
    {
        RequireSameSize(other);
        var count = 0;
        for (var i = 0; i < _bits.Length; i++)
        {
            _bits[i] = (byte)(_bits[i] & other._bits[i]);
            count += _bits[i];
        }
        _count = count;
    }

    // Dilate: a pixel is set when some set pixel lies under the disc around it, so each row's runs of set pixels
    // are spread onto the rows within the radius, widened by the disc's half-width at that row offset. Erode: a
    // pixel stays when no empty cell lies under its disc, so the empty runs are spread the same way and cleared.
    // Cells outside the grid count as set (isOutsideSet) or as empty; the disc reaches past the grid exactly when
    // its (2r + 1)² square does, since it contains the square's four edge midpoints.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

        var spreadValue = isDilate ? (byte)1 : (byte)0;
        var runs = RowRuns(spreadValue);
        var result = new PixelMask(Width, Height);
        if (!isDilate)
        {
            // Before the empty runs are spread: full wherever the disc stays on the grid, or everywhere when
            // the outside counts as set.
            var margin = isOutsideSet ? 0 : radius;
            if (Width - margin > margin)
            {
                for (var y = margin; y < Height - margin; y++)
                {
                    result._bits.AsSpan((y * Width) + margin, Width - (2 * margin)).Fill(1);
                }
            }
        }

        var fill = isDilate ? (byte)1 : (byte)0;
        for (var y = 0; y < Height; y++)
        {
            var row = result._bits.AsSpan(y * Width, Width);
            for (var dy = Math.Max(-radius, -y); dy <= Math.Min(radius, Height - 1 - y); dy++)
            {
                var half = halfWidths[dy + radius];
                var sourceRow = y + dy;
                for (var run = runs.RowFirst[sourceRow]; run < runs.RowFirst[sourceRow + 1]; run++)
                {
                    var from = Math.Max(0, runs.Starts[run] - half);
                    var to = Math.Min(Width, runs.Ends[run] + half);
                    row[from..to].Fill(fill);
                }
            }
        }
        result._count = result._bits.AsSpan().Count((byte)1);
        return result;
    }

    // Each row's runs of pixels equal to `value`: run i spans Starts[i] (inclusive) to Ends[i] (exclusive), and
    // row y's runs are RowFirst[y] to RowFirst[y + 1] (exclusive).
    private (List<int> Starts, List<int> Ends, int[] RowFirst) RowRuns(byte value)
    {
        var starts = new List<int>();
        var ends = new List<int>();
        var rowFirst = new int[Height + 1];
        for (var y = 0; y < Height; y++)
        {
            rowFirst[y] = starts.Count;
            var row = _bits.AsSpan(y * Width, Width);
            var x = 0;
            while (x < Width)
            {
                var start = row[x..].IndexOf(value);
                if (start < 0)
                {
                    break;
                }
                x += start;
                var length = row[x..].IndexOfAnyExcept(value);
                var end = length < 0 ? Width : x + length;
                starts.Add(x);
                ends.Add(end);
                x = end;
            }
        }
        rowFirst[Height] = starts.Count;
        return (starts, ends, rowFirst);
    }

    private void RequireSameSize(PixelMask other)
    {
        if (other.Width != Width || other.Height != Height)
        {
            throw new ArgumentException("Masks must have the same size.", nameof(other));
        }
    }
}
