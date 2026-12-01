using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Regions.Wand;

namespace LiveWallpaper.Core.Tests.Regions.Wand;

public sealed class OutlineMergeTests
{
    private const int Size = 512;

    private static readonly int ClosingRadius = WandGrab.ClosingRadiusFor(Size, Size);

    // A hand-edited outline: off-grid coordinates, clockwise on screen.
    private static readonly RegionPoint[] HandEdited =
    [
        new(0.20, 0.15), new(0.35, 0.12), new(0.52, 0.14), new(0.68, 0.18), new(0.74, 0.33), new(0.72, 0.50),
        new(0.75, 0.66), new(0.66, 0.83), new(0.48, 0.86), new(0.31, 0.82), new(0.18, 0.66), new(0.15, 0.40),
    ];

    private static PixelMask Disc(double cx, double cy, double radius)
    {
        var mask = new PixelMask(Size, Size);
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var dx = x + 0.5 - cx;
                var dy = y + 0.5 - cy;
                mask[x, y] = (dx * dx) + (dy * dy) <= radius * radius;
            }
        }
        return mask;
    }

    // A disc bulging out of the hand-edited outline's right side, around its (0.72, 0.50) corner.
    private static PixelMask RightBump() => Disc(0.73 * Size, 0.5 * Size, 45);

    private static PixelMask Union(PixelMask a, PixelMask b)
    {
        var union = a.Clone();
        union.UnionWith(b);
        return union;
    }

    private static PixelMask Raster(IReadOnlyList<RegionPoint> polygon) => PixelMask.Rasterize(polygon, Size, Size);

    private static MergedOutline MergeAdded(IReadOnlyList<RegionPoint> oldPoints, PixelMask added, int maxPoints = RegionSet.MaxPoints)
    {
        var oldMask = Raster(oldPoints);
        return OutlineMerge.Merge(oldPoints, oldMask, Union(oldMask, added), ClosingRadius, maxPoints);
    }

    // Every expected corner appears with identical coordinates, and walking the result meets them in
    // the same cyclic order (one wrap-around at most).
    private static void AssertKeptInCyclicOrder(IReadOnlyList<RegionPoint> result, IReadOnlyList<RegionPoint> expected)
    {
        var indices = expected.Select(p => result.ToList().IndexOf(p)).ToArray();
        Assert.All(indices, static i => Assert.True(i >= 0));
        var descents = 0;
        for (var i = 0; i < indices.Length; i++)
        {
            if (indices[(i + 1) % indices.Length] <= indices[i])
            {
                descents++;
            }
        }
        Assert.True(descents <= 1, $"Kept corners are out of order: {string.Join(", ", indices)}");
    }

    private static RegionPoint[] Circle(int count, double radiusPx) =>
    [
        .. Enumerable.Range(0, count).Select(i =>
        {
            var angle = 2 * Math.PI * i / count;
            return new RegionPoint(0.5 + (radiusPx * Math.Cos(angle) / Size), 0.5 + (radiusPx * Math.Sin(angle) / Size));
        }),
    ];

    [Fact]
    public void BumpOnTheRight_KeepsEveryLeftCornerExactly()
    {
        var merged = MergeAdded(HandEdited, RightBump());

        AssertKeptInCyclicOrder(merged.Points, [.. HandEdited.Where(static p => p.X < 0.5)]);
    }

    [Fact]
    public void BumpOnTheRight_ResultFollowsTheNewPiece()
    {
        var newPiece = Union(Raster(HandEdited), RightBump());

        var merged = OutlineMerge.Merge(HandEdited, Raster(HandEdited), newPiece, ClosingRadius, RegionSet.MaxPoints);

        Assert.InRange(Raster(merged.Points).Xor(newPiece).Count, 0, newPiece.Count / 100);
    }

    [Fact]
    public void BumpOnTheRight_IsNotReportedAsFullySimplified()
    {
        var merged = MergeAdded(HandEdited, RightBump());

        Assert.False(merged.WasFullySimplified);
        Assert.True(OutlineTracer.IsSimple(merged.Points));
    }

    [Fact]
    public void CounterClockwiseRegion_KeepsCornersInTheirOriginalOrder()
    {
        RegionPoint[] counterClockwise = [.. Enumerable.Reverse(HandEdited)];

        var merged = MergeAdded(counterClockwise, RightBump());

        AssertKeptInCyclicOrder(merged.Points, [.. counterClockwise.Where(static p => p.X < 0.5)]);
    }

    [Fact]
    public void UnchangedMask_ReturnsTheOldPointsUntouched()
    {
        var oldMask = Raster(HandEdited);

        var merged = OutlineMerge.Merge(HandEdited, oldMask, oldMask.Clone(), ClosingRadius, RegionSet.MaxPoints);

        Assert.Equal(HandEdited, merged.Points);
        Assert.False(merged.WasFullySimplified);
    }

    [Fact]
    public void SixtyTwoPointRegionPlusBump_StaysWithinLimitAndKeepsFarCorners()
    {
        var circle = Circle(62, 150);

        var merged = MergeAdded(circle, Disc(256 + 150, 256, 40));

        Assert.InRange(merged.Points.Count, RegionGeometry.MinPoints, RegionSet.MaxPoints);
        Assert.True(OutlineTracer.IsSimple(merged.Points));
        Assert.False(merged.WasFullySimplified);
        AssertKeptInCyclicOrder(merged.Points, [.. circle.Where(static p => p.X < 0.5)]);
    }

    [Fact]
    public void SixtyFourPointRegionPlusLargeGrowth_FallsBackToFullSimplify()
    {
        // A long straight right edge, then a 62-corner sawtooth back up the left side. The growth bulges
        // out of the middle of the right edge, so every one of the 64 corners stays outside the changed
        // zone and there is no room left for the new stretch.
        var points = new List<RegionPoint> { new(0.7, 0.2), new(0.7, 0.8) };
        for (var i = 0; i < 62; i++)
        {
            points.Add(new RegionPoint(i % 2 == 0 ? 0.3 : 0.25, 0.8 - (i * 0.6 / 61)));
        }

        var merged = MergeAdded(points, Disc(0.7 * Size, 256, 60));

        Assert.True(merged.WasFullySimplified);
        Assert.InRange(merged.Points.Count, RegionGeometry.MinPoints, RegionSet.MaxPoints);
        Assert.True(OutlineTracer.IsSimple(merged.Points));
    }

    [Fact]
    public void OverBudget_SimplifiesTheNewStretchHarderFirst()
    {
        var merged = MergeAdded(HandEdited, RightBump(), maxPoints: 14);

        Assert.InRange(merged.Points.Count, RegionGeometry.MinPoints, 14);
        Assert.False(merged.WasFullySimplified);
        AssertKeptInCyclicOrder(merged.Points, [.. HandEdited.Where(static p => p.X < 0.5)]);
    }

    [Fact]
    public void ResultIsAlwaysSimple()
    {
        RegionPoint[] lShape = [new(0.2, 0.2), new(0.4, 0.2), new(0.4, 0.6), new(0.8, 0.6), new(0.8, 0.8), new(0.2, 0.8)];

        var merged = MergeAdded(lShape, Disc(0.45 * Size, 0.55 * Size, 40));

        Assert.True(OutlineTracer.IsSimple(merged.Points));
        Assert.InRange(merged.Points.Count, RegionGeometry.MinPoints, RegionSet.MaxPoints);
        AssertKeptInCyclicOrder(merged.Points, [new(0.2, 0.2), new(0.8, 0.8), new(0.2, 0.8)]);
    }

    [Fact]
    public void KeptCornersOutsideTheVisibleCropStayPut()
    {
        RegionPoint[] wide = [new(0.05, 0.3), new(0.5, 0.25), new(0.95, 0.3), new(0.95, 0.7), new(0.5, 0.75), new(0.05, 0.7)];
        // The flood only reaches the desktop-visible crop, x 0.25–0.75.
        var bump = Disc(0.5 * Size, 0.25 * Size, 40);
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (x < 0.25 * Size || x >= 0.75 * Size)
                {
                    bump[x, y] = false;
                }
            }
        }

        var merged = MergeAdded(wide, bump);

        AssertKeptInCyclicOrder(merged.Points, [new(0.95, 0.3), new(0.95, 0.7), new(0.5, 0.75), new(0.05, 0.7), new(0.05, 0.3)]);
    }

    [Fact]
    public void GrowthBetweenTwoCorners_KeepsEveryCornerAndAddsTheBump()
    {
        RegionPoint[] box = [new(0.2, 0.2), new(0.5, 0.18), new(0.7, 0.2), new(0.7, 0.8), new(0.45, 0.82), new(0.2, 0.8)];

        var merged = MergeAdded(box, Disc(0.7 * Size, 256, 50));

        AssertKeptInCyclicOrder(merged.Points, box);
        Assert.True(merged.Points.Max(static p => p.X) > 0.7 + (40.0 / Size));
    }

    [Fact]
    public void BiteOutOfTheRight_KeepsLeftCornersAndLeavesTheBiteOut()
    {
        var oldMask = Raster(HandEdited);
        var bitten = oldMask.Clone();
        bitten.ExceptWith(RightBump());
        var newPiece = bitten.Pieces(1)[0];

        var merged = OutlineMerge.Merge(HandEdited, oldMask, newPiece, ClosingRadius, RegionSet.MaxPoints);

        AssertKeptInCyclicOrder(merged.Points, [.. HandEdited.Where(static p => p.X < 0.5)]);
        Assert.False(RegionGeometry.ContainsPoint(merged.Points, new RegionPoint(345.0 / Size, 0.5)));
    }

    [Fact]
    public void SplitByARemoval_DropsTheCutOffSpikeTipAndKeepsTheRest()
    {
        // Two lobes joined by a bridge; the right lobe has a spike so thin its tip covers no pixel centre,
        // so the tip never enters the changed zone even though the whole right lobe is dropped.
        RegionPoint[] lobes =
        [
            new(0.05, 0.2), new(0.4, 0.2), new(0.4, 0.45), new(0.6, 0.45), new(0.6, 0.2), new(0.745, 0.2), new(0.75, 0.01),
            new(0.755, 0.2), new(0.85, 0.2), new(0.85, 0.8), new(0.6, 0.8), new(0.6, 0.55), new(0.4, 0.55), new(0.4, 0.8), new(0.05, 0.8),
        ];
        var oldMask = Raster(lobes);
        var cut = oldMask.Clone();
        cut.ExceptWith(Disc(0.5 * Size, 0.5 * Size, 40));
        var leftLobe = cut.Pieces(1)[0];

        var merged = OutlineMerge.Merge(lobes, oldMask, leftLobe, ClosingRadius, RegionSet.MaxPoints);

        Assert.False(merged.WasFullySimplified);
        Assert.DoesNotContain(new RegionPoint(0.75, 0.01), merged.Points);
        AssertKeptInCyclicOrder(merged.Points, [new(0.05, 0.2), new(0.4, 0.2), new(0.4, 0.45), new(0.4, 0.55), new(0.4, 0.8), new(0.05, 0.8)]);
    }

    [Fact]
    public void EveryCornerInsideTheChangedZone_TracesTheNewPieceWithoutTheNotice()
    {
        RegionPoint[] small = [new(0.45, 0.45), new(0.55, 0.45), new(0.5, 0.55)];
        var newPiece = Union(Raster(small), Disc(256, 256, 100));

        var merged = OutlineMerge.Merge(small, Raster(small), newPiece, ClosingRadius, RegionSet.MaxPoints);

        Assert.False(merged.WasFullySimplified);
        Assert.InRange(merged.Points.Count, RegionGeometry.MinPoints, RegionSet.MaxPoints);
        Assert.InRange(Raster(merged.Points).Xor(newPiece).Count, 0, newPiece.Count / 50);
    }

    [Fact]
    public void MasksOfDifferentSizes_Throw()
    {
        var halfHeight = new PixelMask(Size, Size / 2);
        halfHeight[10, 10] = true;

        var error = Assert.Throws<ArgumentException>(() =>
            OutlineMerge.Merge(HandEdited, Raster(HandEdited), halfHeight, ClosingRadius, RegionSet.MaxPoints));

        Assert.Contains("same size", error.Message);
    }

    [Fact]
    public void EmptyNewPiece_Throws()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            OutlineMerge.Merge(HandEdited, Raster(HandEdited), new PixelMask(Size, Size), ClosingRadius, RegionSet.MaxPoints));

        Assert.Equal("newPiece", error.ParamName);
    }
}
