using LiveWallpaper.Core.Regions.Wand;

namespace LiveWallpaper.Core.Tests.Regions.Wand;

public sealed class PixelMaskTests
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

    [Fact]
    public void Rasterize_SquareCoversItsPixels()
    {
        var mask = PixelMask.Rasterize([new(0.25, 0.25), new(0.75, 0.25), new(0.75, 0.75), new(0.25, 0.75)], 100, 100);

        Assert.InRange(mask.Count, 2401, 2601);
        Assert.True(mask[50, 50]);
        Assert.False(mask[10, 10]);
    }

    [Fact]
    public void Rasterize_IgnoresWindingDirection()
    {
        var clockwise = PixelMask.Rasterize([new(0.2, 0.2), new(0.8, 0.2), new(0.8, 0.8), new(0.2, 0.8)], 50, 50);
        var counterClockwise = PixelMask.Rasterize([new(0.2, 0.2), new(0.2, 0.8), new(0.8, 0.8), new(0.8, 0.2)], 50, 50);

        Assert.Equal(clockwise.Count, counterClockwise.Count);
        Assert.Equal(0, clockwise.Xor(counterClockwise).Count);
    }

    [Fact]
    public void Rasterize_PolygonWithFewerThanThreePointsIsEmpty()
    {
        var mask = PixelMask.Rasterize([new(0.1, 0.1), new(0.9, 0.9)], 20, 20);

        Assert.Equal(0, mask.Count);
    }

    [Fact]
    public void Close_BridgesAGapNarrowerThanTwiceTheRadius()
    {
        var mask = Block(80, 40, 10, 10, 30, 30);
        mask.UnionWith(Block(80, 40, 34, 10, 54, 30));

        Assert.Single(mask.Close(3).Pieces(1));
    }

    [Fact]
    public void Close_KeepsAGapWiderThanTwiceTheRadius()
    {
        var mask = Block(100, 40, 10, 10, 30, 30);
        mask.UnionWith(Block(100, 40, 50, 10, 70, 30));

        Assert.Equal(2, mask.Close(3).Pieces(1).Count);
    }

    [Fact]
    public void Dilate_GrowsABlockByTheRadiusOnEachSide()
    {
        var grown = Block(40, 40, 15, 15, 25, 25).Dilate(2);

        Assert.True(grown[13, 20]);
        Assert.True(grown[26, 20]);
        Assert.False(grown[12, 20]);
        Assert.False(grown[27, 20]);
    }

    [Fact]
    public void Erode_ShrinksABlockByTheRadiusOnEachSide()
    {
        var shrunk = Block(40, 40, 10, 10, 30, 30).Erode(2);

        Assert.True(shrunk[12, 20]);
        Assert.True(shrunk[27, 20]);
        Assert.False(shrunk[11, 20]);
        Assert.False(shrunk[28, 20]);
    }

    [Fact]
    public void Erode_TreatsTheImageBorderAsEmpty()
    {
        var shrunk = Block(10, 10, 0, 0, 10, 10).Erode(1);

        Assert.False(shrunk[0, 5]);
        Assert.True(shrunk[1, 5]);
    }

    [Fact]
    public void Pieces_FillHoles()
    {
        var ring = Disc(80, 80, 40, 40, 30);
        ring.ExceptWith(Disc(80, 80, 40, 40, 10));
        Assert.False(ring[40, 40]);

        var pieces = ring.Pieces(1);

        Assert.Single(pieces);
        Assert.True(pieces[0][40, 40]);
    }

    [Fact]
    public void Pieces_DropSpecksBelowMinimum()
    {
        var mask = Block(100, 100, 10, 10, 40, 40);
        mask[60, 60] = true;
        mask[80, 10] = true;
        mask[10, 80] = true;

        Assert.Single(mask.Pieces(10));
    }

    [Fact]
    public void Pieces_AreLargestFirst()
    {
        var mask = Block(100, 100, 5, 5, 15, 15);
        mask.UnionWith(Block(100, 100, 50, 50, 80, 80));

        var pieces = mask.Pieces(1);

        Assert.Equal(2, pieces.Count);
        Assert.Equal(900, pieces[0].Count);
        Assert.Equal(100, pieces[1].Count);
    }

    [Fact]
    public void Pieces_JoinDiagonalNeighbours()
    {
        var mask = new PixelMask(10, 10);
        mask[2, 2] = true;
        mask[3, 3] = true;

        Assert.Single(mask.Pieces(1));
    }

    [Fact]
    public void Pieces_DoNotFillAHoleOpenToTheOutside()
    {
        var mask = Block(30, 30, 5, 5, 25, 25);
        mask.ExceptWith(Block(30, 30, 10, 10, 20, 20));
        mask.ExceptWith(Block(30, 30, 14, 5, 16, 12));

        var pieces = mask.Pieces(1);

        Assert.Single(pieces);
        Assert.False(pieces[0][15, 15]);
    }

    [Fact]
    public void ExceptWith_RemovesOverlap()
    {
        var a = Block(20, 20, 0, 0, 10, 10);
        var b = Block(20, 20, 5, 0, 15, 10);

        a.ExceptWith(b);

        Assert.Equal(50, a.Count);
        Assert.True(a[4, 5]);
        Assert.False(a[5, 5]);
    }

    [Fact]
    public void UnionWith_AddsPixelsAndKeepsCountInSync()
    {
        var a = Block(20, 20, 0, 0, 10, 10);

        a.UnionWith(Block(20, 20, 5, 0, 15, 10));

        Assert.Equal(150, a.Count);
    }

    [Fact]
    public void Overlaps_IsTrueOnlyWhenPixelsAreShared()
    {
        var a = Block(20, 20, 0, 0, 10, 10);

        Assert.True(a.Overlaps(Block(20, 20, 9, 9, 15, 15)));
        Assert.False(a.Overlaps(Block(20, 20, 10, 0, 15, 10)));
    }

    [Fact]
    public void Xor_KeepsPixelsInExactlyOneMask()
    {
        var a = Block(20, 20, 0, 0, 10, 10);
        var b = Block(20, 20, 5, 0, 15, 10);

        var xor = a.Xor(b);

        Assert.Equal(100, xor.Count);
        Assert.True(xor[2, 2]);
        Assert.False(xor[7, 2]);
        Assert.True(xor[12, 2]);
    }

    [Fact]
    public void Clone_IsIndependentOfTheOriginal()
    {
        var original = Block(10, 10, 0, 0, 5, 5);

        var copy = original.Clone();
        copy[9, 9] = true;

        Assert.False(original[9, 9]);
        Assert.Equal(25, original.Count);
        Assert.Equal(26, copy.Count);
    }

    [Fact]
    public void Indexer_SetAndClearUpdateCount()
    {
        var mask = new PixelMask(5, 5);

        mask[1, 1] = true;
        mask[1, 1] = true;
        mask[2, 2] = true;
        mask[1, 1] = false;

        Assert.Equal(1, mask.Count);
    }

    [Fact]
    public void Close_LeavesABorderTouchingBlockUnchanged()
    {
        var mask = Block(30, 30, 0, 0, 30, 30);

        var closed = mask.Close(3);

        Assert.Equal(900, closed.Count);
    }

    [Fact]
    public void Close_ContainsTheOriginalWhenTouchingAllFourEdges()
    {
        var mask = Block(40, 40, 0, 10, 40, 20);
        mask.UnionWith(Block(40, 40, 10, 0, 20, 40));

        var closed = mask.Close(2);

        var lost = mask.Clone();
        lost.ExceptWith(closed);
        Assert.Equal(0, lost.Count);
    }

    [Fact]
    public void Pieces_DropAnIslandInsideAnotherPiecesHole()
    {
        var ring = Disc(80, 80, 40, 40, 30);
        ring.ExceptWith(Disc(80, 80, 40, 40, 15));
        var island = Disc(80, 80, 40, 40, 5);
        ring.UnionWith(island);

        var pieces = ring.Pieces(1);

        Assert.Single(pieces);
        Assert.True(pieces[0][40, 40]);
        Assert.True(pieces[0][44, 40]);
    }
}
