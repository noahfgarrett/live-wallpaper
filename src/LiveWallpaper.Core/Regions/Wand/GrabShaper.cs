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
    private readonly Dictionary<Region, WindowPiece> _rasters;
    private WindowPiece? _nearGrab;

    private GrabShaper(
        int width, int height, int closingRadius, int minPiecePixels, WindowPiece grab, IReadOnlyList<WindowPiece> pieces, Dictionary<Region, WindowPiece> rasters)
    {
        _width = width;
        _height = height;
        _closingRadius = closingRadius;
        _minPiecePixels = minPiecePixels;
        _grab = grab;
        GrabPieces = pieces;
        _rasters = rasters;
    }

    /// <summary>The grab's own pieces, largest first, holes filled: what it adds as new regions.</summary>
    public IReadOnlyList<WindowPiece> GrabPieces { get; }

    // Everything within the widest gap closing bridges: the reach of "touches" and of gap closing. Worked out
    // on first use, since a grab that only becomes new regions never needs it.
    private WindowPiece NearGrab
    {
        get
        {
            if (_nearGrab is null)
            {
                var nearWindow = Pad(_grab.Window, 2 * _closingRadius);
                _nearGrab = new WindowPiece(Place(_grab, nearWindow).Dilate(2 * _closingRadius), nearWindow);
            }
            return _nearGrab;
        }
    }

    /// <summary>
    /// Grows an adding grab by <see cref="WandGrabRequest.GrowPx"/> (never past <see cref="WandGrabRequest.Limit"/>),
    /// closes its gaps and drops its specks.
    /// An adding grab also has its holes filled; a removing grab keeps them, so a ring removes only the ring.
    /// Null when nothing is left.
    /// </summary>
    public static GrabShaper? Prepare(WandGrabRequest request)
    {
        var grab = request.Grab;
        if (grab.Bounds() is not { } bounds)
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
        if (Intersect(window, request.Limit) is not { } limit)
        {
            return null;
        }
        var local = Place(new WindowPiece(grab, new PixelRect(0, 0, width, height)), window);
        if (grow > 0)
        {
            local = local.Dilate(grow);
        }
        // The desktop shows nothing past the limit, so neither the grab nor the wind margin reaches past it.
        if (limit != window)
        {
            local = Place(new WindowPiece(Place(new WindowPiece(local, window), limit), limit), window);
        }
        local = local.Close(radius);
        var pieces = local.Pieces(minPixels);
        if (pieces.Count == 0)
        {
            return null;
        }

        var kept = pieces[0].Clone();
        foreach (var piece in pieces.Skip(1))
        {
            kept.UnionWith(piece);
        }
        if (request.IsRemove)
        {
            // Specks out, holes kept: only pixels the closed grab has and some kept piece covers.
            kept.IntersectWith(local);
        }

        // Not null: `kept` contains the first piece, which has at least minPixels ≥ 1 pixels.
        var keptBounds = kept.Bounds() ?? throw new InvalidOperationException("A kept piece has no pixels.");
        var keptWindow = new PixelRect(
            window.Left + keptBounds.Left, window.Top + keptBounds.Top, window.Left + keptBounds.Right, window.Top + keptBounds.Bottom);
        return new GrabShaper(
            width, height, radius, minPixels, new WindowPiece(Place(new WindowPiece(kept, window), keptWindow), keptWindow),
            [.. pieces.Select(p => new WindowPiece(p, window))], []);
    }

    /// <summary>
    /// A shaper for one piece of this grab (or of a region it reshaped) on its own, as an adding grab: for a piece
    /// that ended up apart from the receiving region and goes to another region. Null when the piece is empty.
    /// </summary>
    public GrabShaper? ForPiece(WindowPiece piece)
    {
        if (piece.Mask.Bounds() is not { } local)
        {
            return null;
        }
        var window = Offset(local, piece.Window);
        var trimmed = new WindowPiece(Place(piece, window), window);
        return new GrabShaper(_width, _height, _closingRadius, _minPiecePixels, trimmed, [trimmed], _rasters);
    }

    /// <summary>
    /// Whether an adding grab touches the region: some grabbed pixel lies within the gap-closing distance
    /// (twice the closing radius, the widest gap closing bridges) of the region's filled area.
    /// </summary>
    public bool Touches(Region region) => Overlaps(NearGrab, region);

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
                if (raster.Mask[x - raster.Window.Left, y - raster.Window.Top] && piece.Mask[x - piece.Window.Left, y - piece.Window.Top])
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// The region with the grab added or removed: gaps the grab leaves are closed, specks dropped, and of the
    /// pieces near the grab, the one sharing most pixels with the region keeps its outline through
    /// <see cref="OutlineMerge.Merge(IReadOnlyList{RegionPoint}, WindowPiece, WindowPiece, WindowPiece?, int, int, int, int)"/>.
    /// The other pieces near the grab are returned for the caller to place.
    /// </summary>
    /// <remarks>
    /// Gap closing only adds pixels near the grab (within twice the closing radius): closing the whole
    /// region would also round every sharp inward corner the user drew, far from the grab, and those
    /// corners would then be traced over. A removing grab is subtracted again after closing, so the pixels
    /// it took stay out. For the same reason, what the pixel clean-up changes far from the grab doesn't count
    /// as changed: joining diagonal contacts, and dropping specks and pieces that were already apart from the
    /// rest (a thin hand-drawn spike rasterizes to stray pixels near its tip). Those parts keep the user's
    /// corners and are never split off or dropped as regions of their own.
    /// </remarks>
    public Reshaped Reshape(Region region, bool isRemove)
    {
        var raster = Raster(region);
        var nearGrab = NearGrab;
        var nearWindow = nearGrab.Window;
        // Every pixel the result can have: the region's, an adding grab's, and gap closing's additions, which
        // lie within one radius of those.
        var reach = isRemove ? BoundsOf(region) : Union(BoundsOf(region), _grab.Window);
        var window = Pad(reach, _closingRadius + 1);
        var old = Place(raster, window);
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
        if (combined.Bounds() is { } combinedBounds
            && Intersect(nearWindow, Pad(Offset(combinedBounds, window), _closingRadius)) is { } additions)
        {
            // Closing adds nothing farther than one radius from the pixels, and is exact where the window it
            // runs on reaches twice the radius further (or to the image's edge).
            var closeWindow = Pad(additions, (2 * _closingRadius) + 1);
            var closed = Place(new WindowPiece(combined, window), closeWindow).Close(_closingRadius);
            for (var y = additions.Top; y < additions.Bottom; y++)
            {
                for (var x = additions.Left; x < additions.Right; x++)
                {
                    if (closed[x - closeWindow.Left, y - closeWindow.Top] && nearGrab.Mask[x - nearWindow.Left, y - nearWindow.Top])
                    {
                        combined[x - window.Left, y - window.Top] = true;
                    }
                }
            }
        }
        if (isRemove)
        {
            combined.ExceptWith(grab);
        }
        // Gap closing leaves a one-pixel diagonal line (a twig the 8-connected flood followed) as it is, and the
        // trace touches itself all along such a line, so OutlineMerge could not stitch the user's corners in and
        // would re-simplify the whole outline.
        var unjoined = combined.Clone();
        combined.JoinDiagonalContacts();

        var pieces = combined.Pieces(_minPiecePixels);
        if (pieces.Count == 0)
        {
            return new Reshaped(null, []);
        }
        var near = Place(nearGrab, window);
        var nearPieces = pieces.Where(p => p.Overlaps(near)).ToList();
        // Only pieces left over from the region far from the grab: the largest stands for it.
        List<PixelMask> candidates = nearPieces.Count > 0 ? nearPieces : [pieces[0]];
        var main = candidates[0];
        var mainOverlap = -1;
        foreach (var candidate in candidates)
        {
            var overlap = SharedPixels(candidate, old);
            if (overlap > mainOverlap)
            {
                main = candidate;
                mainOverlap = overlap;
            }
        }

        // Far from the grab, the pixels the join added and the pixels no kept piece has (specks, and pieces
        // already apart from the rest) differ from the region's raster without the grab changing anything there.
        var kept = main.Clone();
        candidates.ForEach(kept.UnionWith);
        var unchanged = combined.Clone();
        unchanged.ExceptWith(unjoined);
        var dropped = combined.Clone();
        dropped.ExceptWith(kept);
        // A dropped piece the grab touches is the grab's own doing (a removal split it off), so it is not unchanged.
        // Pieces fills holes, hence the intersection with what was dropped.
        foreach (var piece in dropped.Pieces(1).Where(p => !p.Overlaps(near)))
        {
            var filledHoles = piece.Clone();
            filledHoles.ExceptWith(dropped);
            piece.ExceptWith(filledHoles);
            unchanged.UnionWith(piece);
        }
        unchanged.ExceptWith(near);

        var outline = OutlineMerge.Merge(
            region.Points, raster, new WindowPiece(main, window), new WindowPiece(unchanged, window), _width, _height, _closingRadius, RegionSet.MaxPoints);
        return new Reshaped(outline, [.. candidates.Where(p => p != main).Select(p => new WindowPiece(p, window))]);
    }

    /// <summary>
    /// The piece's traced outer boundary, simplified to at most <see cref="RegionSet.MaxPoints"/> corners.
    /// Diagonal-only contacts are joined first: a ring touching itself along a one-pixel twig would make
    /// Simplify raise its tolerance until the twig vanished, flattening the whole shape with it.
    /// </summary>
    public IReadOnlyList<RegionPoint> Outline(WindowPiece piece)
    {
        var joined = piece.Mask.Clone();
        joined.JoinDiagonalContacts();
        var trace = OutlineTracer.Trace(joined, piece.Window.Left, piece.Window.Top, _width, _height);
        return OutlineTracer.Simplify(trace, RegionSet.MaxPoints, 1, _width, _height);
    }

    // The region's filled area on a window over its bounds, which hold every pixel it covers.
    private WindowPiece Raster(Region region)
    {
        if (!_rasters.TryGetValue(region, out var raster))
        {
            var bounds = BoundsOf(region);
            raster = new WindowPiece(PixelMask.Rasterize(region.Points, _width, _height, bounds), bounds);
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

    private static PixelRect Pad(PixelRect r, int by, int width, int height) =>
        new(Math.Max(0, r.Left - by), Math.Max(0, r.Top - by), Math.Min(width, r.Right + by), Math.Min(height, r.Bottom + by));

    // A rectangle on a window's grid moved onto the image's.
    private static PixelRect Offset(PixelRect local, PixelRect window) =>
        new(local.Left + window.Left, local.Top + window.Top, local.Right + window.Left, local.Bottom + window.Top);

    private static PixelRect Union(PixelRect a, PixelRect b) =>
        new(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

    private static PixelRect? Intersect(PixelRect a, PixelRect b)
    {
        var r = new PixelRect(Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top), Math.Min(a.Right, b.Right), Math.Min(a.Bottom, b.Bottom));
        return r.Left < r.Right && r.Top < r.Bottom ? r : null;
    }

    // A window-sized mask holding the piece's pixels that fall inside the window.
    private static PixelMask Place(WindowPiece piece, PixelRect window) =>
        PixelMask.Placed(piece.Mask, piece.Window.Left, piece.Window.Top, window);

    private static int SharedPixels(PixelMask a, PixelMask b) => a.CountShared(b);
}
