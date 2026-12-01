using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Regions.Wand;

namespace LiveWallpaper.Core.Tests.Regions.Wand;

public sealed class OutlineTracerTests
{
    private static PixelMask Block(int width, int height, int left, int top, int right, int bottom)
    {
        var mask = new PixelMask(width, height);
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                mask[x, y] = true;
            }
        }
        return mask;
    }

    private static PixelMask Disc(int width, int height, int cx, int cy, int radius)
    {
        var mask = new PixelMask(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var dx = x - cx;
                var dy = y - cy;
                mask[x, y] = (dx * dx) + (dy * dy) <= radius * radius;
            }
        }
        return mask;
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

    [Fact]
    public void Disc_TracesAndSimplifiesWithinTwoPercentArea()
    {
        var outline = OutlineTracer.Simplify(OutlineTracer.Trace(Disc(256, 256, 128, 128, 60)), 64, 1, 256, 256);

        var expected = Math.PI * 60 * 60 / (256.0 * 256.0);
        Assert.InRange(outline.Count, 3, 64);
        Assert.InRange(SignedArea(outline), expected * 0.98, expected * 1.02);
    }

    [Fact]
    public void Square_SimplifiesToFourCorners()
    {
        var outline = OutlineTracer.Simplify(OutlineTracer.Trace(Block(100, 100, 30, 30, 70, 70)), 64, 1, 100, 100);

        Assert.Equal(4, outline.Count);
        Assert.Equal(
            new[] { new RegionPoint(0.3, 0.3), new RegionPoint(0.7, 0.3), new RegionPoint(0.7, 0.7), new RegionPoint(0.3, 0.7) }.OrderBy(static p => p.X).ThenBy(static p => p.Y),
            outline.OrderBy(static p => p.X).ThenBy(static p => p.Y));
    }

    [Fact]
    public void Trace_SquareIsItsFourCornersClockwiseWithoutAClosingRepeat()
    {
        var trace = OutlineTracer.Trace(Block(10, 10, 2, 3, 6, 8));

        Assert.Equal([new(0.2, 0.3), new(0.6, 0.3), new(0.6, 0.8), new(0.2, 0.8)], trace);
    }

    [Fact]
    public void Trace_EnclosesExactlyThePiecePixels()
    {
        var piece = Disc(128, 96, 60, 50, 30);

        var trace = OutlineTracer.Trace(piece);

        Assert.True(SignedArea(trace) > 0);
        Assert.Equal(piece.Count / (128.0 * 96.0), SignedArea(trace), 9);
        Assert.Equal(piece.Count, PixelMask.Rasterize(trace, 128, 96).Count);
        Assert.Equal(0, PixelMask.Rasterize(trace, 128, 96).Xor(piece).Count);
    }

    [Fact]
    public void Ring_TracesTheOuterBoundaryOnly()
    {
        var ring = Disc(200, 200, 100, 100, 50);
        ring.ExceptWith(Disc(200, 200, 100, 100, 25));
        var piece = ring.Pieces(1)[0];

        var trace = OutlineTracer.Trace(piece);

        Assert.True(RegionGeometry.ContainsPoint(trace, new RegionPoint(0.5025, 0.5025)));
        Assert.Equal(piece.Count / (200.0 * 200.0), SignedArea(trace), 9);
    }

    [Fact]
    public void Trace_DiagonallyTouchingPixelsFormOneRingThatTouchesItselfAtThePinch()
    {
        var mask = new PixelMask(4, 4);
        mask[1, 1] = true;
        mask[2, 2] = true;

        var trace = OutlineTracer.Trace(mask);

        Assert.Equal(
            [new(0.25, 0.25), new(0.5, 0.25), new(0.5, 0.5), new(0.75, 0.5), new(0.75, 0.75), new(0.5, 0.75), new(0.5, 0.5), new(0.25, 0.5)],
            trace);
    }

    [Fact]
    public void PinchedBlocks_SimplifyToASimplePolygon()
    {
        var mask = Block(100, 100, 10, 10, 30, 30);
        mask.UnionWith(Block(100, 100, 30, 30, 50, 50));

        var outline = OutlineTracer.Simplify(OutlineTracer.Trace(mask), 64, 1, 100, 100);

        Assert.InRange(outline.Count, 3, 64);
        Assert.True(OutlineTracer.IsSimple(outline));
    }

    [Fact]
    public void JaggedFoliageShape_StaysSimpleAndWithinLimit()
    {
        const int Size = 512;
        const int Lobes = 300;
        var random = new Random(1);
        var star = new List<RegionPoint>();
        for (var i = 0; i < Lobes * 2; i++)
        {
            var angle = Math.PI * i / Lobes;
            var radius = i % 2 == 0 ? 160 + (random.NextDouble() * 80) : 90 + (random.NextDouble() * 50);
            star.Add(new RegionPoint((256 + (radius * Math.Cos(angle))) / Size, (256 + (radius * Math.Sin(angle))) / Size));
        }
        var piece = PixelMask.Rasterize(star, Size, Size).Pieces(1)[0];

        var outline = OutlineTracer.Simplify(OutlineTracer.Trace(piece), 64, 1, Size, Size);

        Assert.InRange(outline.Count, 3, 64);
        Assert.True(OutlineTracer.IsSimple(outline));
    }

    [Fact]
    public void AllPointsAreInsideTheUnitSquare()
    {
        var piece = Block(80, 60, 50, 20, 80, 60);

        var trace = OutlineTracer.Trace(piece);
        var outline = OutlineTracer.Simplify(trace, 64, 1, 80, 60);

        Assert.All(trace.Concat(outline), static p =>
        {
            Assert.InRange(p.X, 0, 1);
            Assert.InRange(p.Y, 0, 1);
        });
        Assert.Equal(1.0, trace.Max(static p => p.X));
        Assert.Equal(1.0, trace.Max(static p => p.Y));
    }

    [Fact]
    public void Simplify_SinglePixelStillHasAtLeastThreePoints()
    {
        var mask = new PixelMask(20, 20);
        mask[7, 9] = true;

        var outline = OutlineTracer.Simplify(OutlineTracer.Trace(mask), 64, 1, 20, 20);

        Assert.InRange(outline.Count, 3, 64);
        Assert.True(OutlineTracer.IsSimple(outline));
    }

    [Fact]
    public void Simplify_MeasuresToleranceInPixelsOnNonSquareImages()
    {
        // A 1-pixel notch in a wide, short image is 1/400 wide but 1/20 tall in normalized units.
        var mask = Block(400, 20, 100, 5, 300, 15);
        mask[200, 5] = false;

        var outline = OutlineTracer.Simplify(OutlineTracer.Trace(mask), 64, 2, 400, 20);

        Assert.Equal(4, outline.Count);
    }

    [Fact]
    public void Simplify_ReachesTheCornerBudget()
    {
        var outline = OutlineTracer.Simplify(OutlineTracer.Trace(Disc(256, 256, 128, 128, 100)), 8, 1, 256, 256);

        Assert.InRange(outline.Count, 3, 8);
        Assert.True(OutlineTracer.IsSimple(outline));
    }

    [Fact]
    public void Simplify_KeepsClockwiseOrder()
    {
        var outline = OutlineTracer.Simplify(OutlineTracer.Trace(Disc(256, 256, 128, 128, 60)), 64, 1, 256, 256);

        Assert.True(SignedArea(outline) > 0);
    }

    [Fact]
    public void IsSimple_DetectsABowTie()
    {
        Assert.False(OutlineTracer.IsSimple([new(0, 0), new(1, 1), new(1, 0), new(0, 1)]));
    }

    [Fact]
    public void IsSimple_AcceptsASquare()
    {
        Assert.True(OutlineTracer.IsSimple([new(0, 0), new(1, 0), new(1, 1), new(0, 1)]));
    }

    [Fact]
    public void IsSimple_RejectsARingThatTouchesItself()
    {
        Assert.False(OutlineTracer.IsSimple([new(0, 0), new(0.5, 0), new(0.5, 0.5), new(1, 0.5), new(1, 1), new(0.5, 1), new(0.5, 0.5), new(0, 0.5)]));
    }

    [Fact]
    public void IsSimple_RejectsAnEdgeThatFoldsBack()
    {
        Assert.False(OutlineTracer.IsSimple([new(0, 0), new(1, 0), new(0.5, 0)]));
    }
}
