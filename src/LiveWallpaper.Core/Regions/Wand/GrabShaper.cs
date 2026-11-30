namespace LiveWallpaper.Core.Regions.Wand;

/// <summary>Pixels within a window of the work image: <see cref="Mask"/> is window-sized and placed at <see cref="Window"/>.</summary>
internal sealed record WindowPiece(PixelMask Mask, PixelRect Window);

/// <summary>A region after a grab: its new outline (null when nothing of it is left) and any pieces that split off.</summary>
internal sealed record Reshaped(MergedOutline? Main, IReadOnlyList<WindowPiece> Others);

/// <summary>
/// The pixel side of applying one wand grab: the grab grown (wind) and gap-closed with specks dropped, which
/// regions it touches, and each changed region's pieces and outlines. Morphology runs on windows around the
/// grab and piece-finding on a window around the grab and the region, never on the whole work image.
/// </summary>
internal sealed class GrabShaper
{
    private readonly int _width;
    private readonly int _height;
    private readonly int _closingRadius;
    private readonly int _minPiecePixels;
    private readonly WindowPiece _grab;
    private readonly WindowPiece _nearGrab;
    private readonly Dictionary<Region, PixelMask> _rasters = [];

    private GrabShaper(int width, int height, int closingRadius, int minPiecePixels, WindowPiece grab, IReadOnlyList<WindowPiece> pieces)
    {
        _width = width;
        _height = height;
        _closingRadius = closingRadius;
        _minPiecePixels = minPiecePixels;
        _grab = grab;
        // Everything within the widest gap closing bridges: the reach of "touches" and of gap closing.
        var nearWindow = Pad(grab.Window, 2 * closingRadius);
        _nearGrab = new WindowPiece(Place(grab, nearWindow).Dilate(2 * closingRadius), nearWindow);
        GrabPieces = pieces;
    }

    /// <summary>The grab's own pieces, largest first, holes filled: what it adds as new regions.</summary>
    public IReadOnlyList<WindowPiece> GrabPieces { get; }

    private PixelRect WholeImage => new(0, 0, _width, _height);

    /// <summary>
    /// Grows an adding grab by <see cref="WandGrabRequest.GrowPx"/>, closes its gaps and drops its specks.
    /// An adding grab also has its holes filled; a removing grab keeps them, so a ring removes only the ring.
    /// Null when nothing is left.
    /// </summary>
    public static GrabShaper? Prepare(WandGrabRequest request)
    {
        var grab = request.Grab;
        if (BoundsOf(grab) is not { } bounds)
        {
            return null;
        }
        var width = grab.Width;
        var height = grab.Height;
        var radius = WandGrab.ClosingRadiusFor(width, height);
        var minPixels = WandGrab.MinPiecePixels(width, height);
        var grow = request.IsRemove ? 0 : Math.Max(0, request.GrowPx);

        // Room for the growth, and for the closing's dilation to stay clear of the window's edge.
        var window = Pad(bounds, grow + (2 * radius) + 1, width, height);
        var local = Place(new WindowPiece(grab, new PixelRect(0, 0, width, height)), window);
        if (grow > 0)
        {
            local = local.Dilate(grow);
        }
        local = local.Close(radius);
        var pieces = local.Pieces(minPixels);
        if (pieces.Count == 0)
        {
            return null;
        }

        var kept = new PixelMask(local.Width, local.Height);
        foreach (var piece in pieces)
        {
            kept.UnionWith(piece);
        }
        if (request.IsRemove)
        {
            // Specks out, holes kept: only pixels the closed grab has and some kept piece covers.
            for (var y = 0; y < local.Height; y++)
            {
                for (var x = 0; x < local.Width; x++)
                {
                    kept[x, y] = kept[x, y] && local[x, y];
                }
            }
        }

        // Not null: `kept` contains the first piece, which has at least minPixels ≥ 1 pixels.
        var keptBounds = BoundsOf(kept) ?? throw new InvalidOperationException("A kept piece has no pixels.");
        var keptWindow = new PixelRect(
            window.Left + keptBounds.Left, window.Top + keptBounds.Top, window.Left + keptBounds.Right, window.Top + keptBounds.Bottom);
        return new GrabShaper(
            width, height, radius, minPixels, new WindowPiece(Place(new WindowPiece(kept, window), keptWindow), keptWindow),
            [.. pieces.Select(p => new WindowPiece(p, window))]);
    }

    /// <summary>
    /// Whether an adding grab touches the region: some grabbed pixel lies within the gap-closing distance
    /// (twice the closing radius, the widest gap closing bridges) of the region's filled area.
    /// </summary>
    public bool Touches(Region region) => Overlaps(_nearGrab, region);

    /// <summary>Whether the grab shares at least one pixel with the region's filled area.</summary>
    public bool Overlaps(Region region) => Overlaps(_grab, region);

    /// <summary>Whether the pixels share at least one pixel with the region's filled area.</summary>
    public bool Overlaps(WindowPiece piece, Region region)
    {
        if (Intersect(piece.Window, BoundsOf(region)) is not { } area)
        {
            return false;
        }
        var raster = Raster(region);
        for (var y = area.Top; y < area.Bottom; y++)
        {
            for (var x = area.Left; x < area.Right; x++)
            {
                if (raster[x, y] && piece.Mask[x - piece.Window.Left, y - piece.Window.Top])
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// The region with the grab added or removed: gaps the grab leaves are closed, specks dropped, and the
    /// piece sharing most pixels with the region keeps its outline through <see cref="OutlineMerge.Merge"/>.
    /// The other pieces are returned for the caller to place.
    /// </summary>
    /// <remarks>
    /// Gap closing only adds pixels near the grab (within twice the closing radius): closing the whole
    /// region would also round every sharp inward corner the user drew, far from the grab, and those
    /// corners would then be traced over. A removing grab is subtracted again after closing, so the pixels
    /// it took stay out.
    /// </remarks>
    public Reshaped Reshape(Region region, bool isRemove)
    {
        var raster = Raster(region);
        var nearWindow = _nearGrab.Window;
        // Closing is exact on the near window when the window it runs on reaches twice the radius further.
        var closeWindow = Pad(nearWindow, (2 * _closingRadius) + 1);
        var window = Union(BoundsOf(region), closeWindow);
        var old = Place(new WindowPiece(raster, WholeImage), window);
        var grab = Place(_grab, window);

        var combined = old.Clone();
        if (isRemove)
        {
            combined.ExceptWith(grab);
        }
        else
        {
            combined.UnionWith(grab);
        }
        var closed = Place(new WindowPiece(combined, window), closeWindow).Close(_closingRadius);
        for (var y = nearWindow.Top; y < nearWindow.Bottom; y++)
        {
            for (var x = nearWindow.Left; x < nearWindow.Right; x++)
            {
                if (closed[x - closeWindow.Left, y - closeWindow.Top] && _nearGrab.Mask[x - nearWindow.Left, y - nearWindow.Top])
                {
                    combined[x - window.Left, y - window.Top] = true;
                }
            }
        }
        if (isRemove)
        {
            combined.ExceptWith(grab);
        }
        JoinDiagonalContacts(combined);

        var pieces = combined.Pieces(_minPiecePixels);
        if (pieces.Count == 0)
        {
            return new Reshaped(null, []);
        }
        var main = 0;
        var mainOverlap = -1;
        for (var i = 0; i < pieces.Count; i++)
        {
            var overlap = SharedPixels(pieces[i], old);
            if (overlap > mainOverlap)
            {
                main = i;
                mainOverlap = overlap;
            }
        }

        var mainPiece = Place(new WindowPiece(pieces[main], window), WholeImage);
        var outline = OutlineMerge.Merge(region.Points, raster, mainPiece, _closingRadius, RegionSet.MaxPoints);
        return new Reshaped(outline, [.. pieces.Where((_, i) => i != main).Select(p => new WindowPiece(p, window))]);
    }

    /// <summary>
    /// The piece's traced outer boundary, simplified to at most <see cref="RegionSet.MaxPoints"/> corners.
    /// Diagonal-only contacts are joined first: a ring touching itself along a one-pixel twig would make
    /// Simplify raise its tolerance until the twig vanished, flattening the whole shape with it.
    /// </summary>
    public IReadOnlyList<RegionPoint> Outline(WindowPiece piece)
    {
        var window = piece.Window;
        var windowWidth = window.Right - window.Left;
        var windowHeight = window.Bottom - window.Top;
        var joined = piece.Mask.Clone();
        JoinDiagonalContacts(joined);
        // Trace gives pixel corners on the window's grid; round back to whole pixels before moving them onto the image's.
        var trace = OutlineTracer.Trace(joined)
            .Select(p => new RegionPoint(
                (Math.Round(p.X * windowWidth) + window.Left) / _width,
                (Math.Round(p.Y * windowHeight) + window.Top) / _height))
            .ToArray();
        return OutlineTracer.Simplify(trace, RegionSet.MaxPoints, 1, _width, _height);
    }

    // Where two pixels touch only at a corner, adds one of the other two pixels of that 2 × 2 block. Gap
    // closing leaves a one-pixel diagonal line (a twig the 8-connected flood followed) as it is, and the
    // trace touches itself all along such a line, so OutlineMerge could not stitch the user's corners in
    // and would re-simplify the whole outline.
    private static void JoinDiagonalContacts(PixelMask mask)
    {
        for (var y = 0; y < mask.Height - 1; y++)
        {
            for (var x = 0; x < mask.Width - 1; x++)
            {
                var topLeft = mask[x, y];
                var topRight = mask[x + 1, y];
                var bottomLeft = mask[x, y + 1];
                var bottomRight = mask[x + 1, y + 1];
                if (topLeft && bottomRight && !topRight && !bottomLeft)
                {
                    mask[x + 1, y] = true;
                }
                else if (topRight && bottomLeft && !topLeft && !bottomRight)
                {
                    mask[x, y] = true;
                }
            }
        }
    }

    private PixelMask Raster(Region region)
    {
        if (!_rasters.TryGetValue(region, out var raster))
        {
            raster = PixelMask.Rasterize(region.Points, _width, _height);
            _rasters[region] = raster;
        }
        return raster;
    }

    // The pixels a region's filled area can cover: every rasterized pixel centre is inside its bounding box.
    private PixelRect BoundsOf(Region region) => PixelRect.From(
        new NormalizedRect(region.Points.Min(p => p.X), region.Points.Min(p => p.Y), region.Points.Max(p => p.X), region.Points.Max(p => p.Y)),
        _width,
        _height);

    private PixelRect Pad(PixelRect r, int by) => Pad(r, by, _width, _height);

    private static PixelRect? BoundsOf(PixelMask mask)
    {
        if (mask.Count == 0)
        {
            return null;
        }
        var (left, top, right, bottom) = (mask.Width, mask.Height, 0, 0);
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                if (mask[x, y])
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x + 1);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y + 1);
                }
            }
        }
        return new PixelRect(left, top, right, bottom);
    }

    private static PixelRect Pad(PixelRect r, int by, int width, int height) =>
        new(Math.Max(0, r.Left - by), Math.Max(0, r.Top - by), Math.Min(width, r.Right + by), Math.Min(height, r.Bottom + by));

    private static PixelRect Union(PixelRect a, PixelRect b) =>
        new(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

    private static PixelRect? Intersect(PixelRect a, PixelRect b)
    {
        var r = new PixelRect(Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top), Math.Min(a.Right, b.Right), Math.Min(a.Bottom, b.Bottom));
        return r.Left < r.Right && r.Top < r.Bottom ? r : null;
    }

    // A window-sized mask holding the piece's pixels that fall inside the window.
    private static PixelMask Place(WindowPiece piece, PixelRect window)
    {
        var placed = new PixelMask(window.Right - window.Left, window.Bottom - window.Top);
        if (Intersect(piece.Window, window) is not { } area)
        {
            return placed;
        }
        for (var y = area.Top; y < area.Bottom; y++)
        {
            for (var x = area.Left; x < area.Right; x++)
            {
                if (piece.Mask[x - piece.Window.Left, y - piece.Window.Top])
                {
                    placed[x - window.Left, y - window.Top] = true;
                }
            }
        }
        return placed;
    }

    private static int SharedPixels(PixelMask a, PixelMask b)
    {
        var shared = 0;
        for (var y = 0; y < a.Height; y++)
        {
            for (var x = 0; x < a.Width; x++)
            {
                if (a[x, y] && b[x, y])
                {
                    shared++;
                }
            }
        }
        return shared;
    }
}
