using System.Drawing;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Wind;

namespace LiveWallpaper.Core.Tests.Wind;

public sealed class WindFieldTests
{
    private static readonly Size Target = new(400, 400);
    private static readonly RectangleF Bounds = new(0, 0, 400, 400);

    private static Region Box(double l, double t, double r, double b, RegionPoint flow) =>
        new([new(l, t), new(r, t), new(r, b), new(l, b)]) { Flow = flow };

    private static Cell At(WindImage image, int targetX, int targetY) =>
        CellAt(image, targetX / WindField.Downscale, targetY / WindField.Downscale);

    private static Cell CellAt(WindImage image, int x, int y)
    {
        var i = ((y * image.Width) + x) * 4;
        return new Cell(image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2], image.Pixels[i + 3]);
    }

    /// <summary>The largest change of the sway vector between horizontally or vertically neighbouring cells in a box of cells.</summary>
    private static double MaxSwayStep(WindImage image, int left, int top, int right, int bottom)
    {
        var max = 0.0;
        for (var y = top; y <= bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                var c = CellAt(image, x, y);
                if (x < right)
                {
                    max = Math.Max(max, c.DistanceTo(CellAt(image, x + 1, y)));
                }
                if (y < bottom)
                {
                    max = Math.Max(max, c.DistanceTo(CellAt(image, x, y + 1)));
                }
            }
        }
        return max;
    }

    /// <summary>One field cell: the sway vector (direction × peak × height weight), its length before cancelling, and the height weight.</summary>
    private readonly record struct Cell(float SwayX, float SwayY, float Sway, float Height)
    {
        public double Peak => Height > 0 ? Sway / Height : 0;

        public double Length => Math.Sqrt((SwayX * SwayX) + (SwayY * SwayY));

        public double Dx => Length > 0 ? SwayX / Length : 0;

        public double Dy => Length > 0 ? SwayY / Length : 0;

        public double DistanceTo(Cell other) => Math.Sqrt(((SwayX - other.SwayX) * (SwayX - other.SwayX)) + ((SwayY - other.SwayY) * (SwayY - other.SwayY)));
    }

    [Fact]
    public void Build_NoRegions_ReturnsNull()
    {
        Assert.Null(WindField.Build(new RegionSet([]), Bounds, Target));
    }

    [Fact]
    public void Build_ZeroFarOutsideRegions()
    {
        // The field reaches a little past a region's edge (where the mask hides it), but not 80 px.
        var image = WindField.Build(new RegionSet([Box(0.25, 0.25, 0.75, 0.75, new RegionPoint(0, 0.12))]), Bounds, Target);

        Assert.NotNull(image);
        Assert.Equal(100, image.Width);
        Assert.Equal(100, image.Height);
        Assert.Equal(default, At(image, 20, 20));
        Assert.Equal(default, At(image, 380, 380));
        Assert.NotEqual(0, At(image, 200, 200).Peak);
    }

    [Fact]
    public void Build_HeightWeight_ZeroAtBottomOneAtTop()
    {
        var image = WindField.Build(new RegionSet([Box(0.2, 0.2, 0.8, 0.8, new RegionPoint(0.1, 0))]), Bounds, Target);

        Assert.NotNull(image);
        Assert.Equal(0f, At(image, 200, 316).Height, 1);
        Assert.Equal(1f, At(image, 200, 84).Height, 1);
        Assert.True(At(image, 200, 200).Height is > 0.2f and < 0.5f);
    }

    [Fact]
    public void Build_AmplitudeScalesWithArrowLength()
    {
        var one = WindField.Build(new RegionSet([Box(0.2, 0.2, 0.8, 0.8, new RegionPoint(0, 0.1))]), Bounds, Target);
        var two = WindField.Build(new RegionSet([Box(0.2, 0.2, 0.8, 0.8, new RegionPoint(0, 0.2))]), Bounds, Target);

        Assert.NotNull(one);
        Assert.NotNull(two);
        Assert.Equal(0.1f * 0.18f * 400f, At(one, 200, 200).Peak, 3);
        Assert.Equal(2 * At(one, 200, 200).Peak, At(two, 200, 200).Peak, 3);
    }

    [Fact]
    public void Build_AmplitudeIsAspectCorrected()
    {
        // A 0.1-wide arrow on a 2:1 image is 0.2 image heights long.
        var image = WindField.Build(new RegionSet([Box(0.2, 0.2, 0.8, 0.8, new RegionPoint(0.1, 0))]), new RectangleF(0, 0, 800, 400), new Size(800, 400));

        Assert.NotNull(image);
        Assert.Equal(0.2f * 0.18f * 400f, At(image, 400, 200).Peak, 3);
    }

    [Fact]
    public void Build_UpwardArrowOnShortRegion_IsCappedByTheRegionHeight()
    {
        // A 40 px tall region with a long upward arrow: 0.5 × 0.18 × 400 = 36 px uncapped, but the height weight ramps the
        // sway from 0 to full over 40 px, so the peak is held to 0.09 × 40 = 3.6 px.
        var image = WindField.Build(new RegionSet([Box(0.2, 0.4, 0.8, 0.5, new RegionPoint(0, -0.5))]), Bounds, Target);

        Assert.NotNull(image);
        Assert.Equal(3.6f, At(image, 200, 182).Peak, 3);
    }

    [Fact]
    public void Build_DiagonalArrowOnShortRegion_IsCappedByItsVerticalPart()
    {
        // dir = (0.6, -0.8): the cap is 0.09 × 40 / 0.8 = 4.5 px.
        var image = WindField.Build(new RegionSet([Box(0.2, 0.4, 0.8, 0.5, new RegionPoint(0.3, -0.4))]), Bounds, Target);

        Assert.NotNull(image);
        Assert.Equal(4.5f, At(image, 200, 182).Peak, 3);
    }

    [Fact]
    public void Build_SidewaysArrowOnShortRegion_IsNotCapped()
    {
        var image = WindField.Build(new RegionSet([Box(0.2, 0.4, 0.8, 0.5, new RegionPoint(0.5, 0))]), Bounds, Target);

        Assert.NotNull(image);
        Assert.Equal(0.5f * 0.18f * 400f, At(image, 200, 182).Peak, 3);
    }

    [Fact]
    public void Build_DefaultArrowOnNormalRegion_IsNotCapped()
    {
        var image = WindField.Build(new RegionSet([Box(0.2, 0.2, 0.8, 0.8, new RegionPoint(0, 0.12))]), Bounds, Target);

        Assert.NotNull(image);
        Assert.Equal(0.12f * 0.18f * 400f, At(image, 200, 200).Peak, 3);
    }

    [Fact]
    public void Build_LastRegionWins()
    {
        var set = new RegionSet([
            Box(0.0, 0.0, 0.6, 0.6, new RegionPoint(0, 0.12)),
            Box(0.4, 0.4, 1.0, 1.0, new RegionPoint(-0.2, 0)),
        ]);

        var image = WindField.Build(set, Bounds, Target);

        Assert.NotNull(image);
        // Away from the seam (it blends over about 32 px here) the overlap is the second region's alone.
        var overlap = At(image, 240, 240);
        Assert.Equal(-1, overlap.Dx, 3);
        Assert.Equal(0, overlap.Dy, 3);
        Assert.Equal(0.2 * 0.18 * 400, overlap.Peak, 3);
        Assert.Equal(1, At(image, 40, 40).Dy, 3);
    }

    [Fact]
    public void Build_DirectionIsUnitAndFollowsArrow()
    {
        // On a 2:1 image a normalized (0.1, 0.1) arrow points along (200, 100) on screen.
        var image = WindField.Build(new RegionSet([Box(0.2, 0.2, 0.8, 0.8, new RegionPoint(0.1, 0.1))]), new RectangleF(0, 0, 800, 400), new Size(800, 400));

        Assert.NotNull(image);
        var cell = At(image, 400, 200);
        Assert.Equal(2, cell.Dx / cell.Dy, 3);
        Assert.Equal(cell.Sway, cell.Length, 3);
    }

    [Fact]
    public void Build_SingleRegion_SwayIsPeakTimesHeightWeightAlongTheArrow()
    {
        var image = WindField.Build(new RegionSet([Box(0.2, 0.2, 0.8, 0.8, new RegionPoint(-0.12, 0))]), Bounds, Target);

        Assert.NotNull(image);
        var cell = At(image, 200, 200);
        var h = (320 - 202) / 240.0;
        Assert.Equal(0.12 * 0.18 * 400 * Math.Pow(h, 1.5), cell.Sway, 3);
        Assert.Equal(-cell.Sway, cell.SwayX, 4);
        Assert.Equal(0, cell.SwayY, 4);
    }

    [Fact]
    public void Build_OverlapSeam_SwayChangesGraduallyFromCellToCell()
    {
        // A tree and, drawn after it, grass over its lower part, both blowing left: at the grass's top edge (inside the tree)
        // the tree's small sway near its foot meets the grass's full sway. Unblended that is a step of about 8 px in one
        // cell, a shear line; blended it changes at most MaxSeamStepPx per cell, plus the height weight's own ramp.
        var set = new RegionSet([
            Box(0.3, 0.1, 0.6, 0.8, new RegionPoint(-0.12, 0)),
            Box(0.1, 0.6, 0.9, 0.95, new RegionPoint(-0.12, 0)),
        ]);

        var image = WindField.Build(set, Bounds, Target);

        Assert.NotNull(image);
        var ramp = 0.12 * 0.18 * 400 * 1.5 * WindField.Downscale / (0.35 * 400);
        Assert.True(MaxSwayStep(image, 25, 10, 89, 94) <= WindField.MaxSeamStepPx + ramp, $"step {MaxSwayStep(image, 25, 10, 89, 94):F2} px");
    }

    [Fact]
    public void Build_OppositeArrowsSeam_SwayChangesGraduallyFromCellToCell()
    {
        var set = new RegionSet([
            Box(0.1, 0.2, 0.55, 0.8, new RegionPoint(-0.12, 0)),
            Box(0.45, 0.2, 0.9, 0.8, new RegionPoint(0.12, 0)),
        ]);

        var image = WindField.Build(set, Bounds, Target);

        Assert.NotNull(image);
        var ramp = 0.12 * 0.18 * 400 * 1.5 * WindField.Downscale / (0.6 * 400);
        Assert.True(MaxSwayStep(image, 10, 20, 89, 79) <= WindField.MaxSeamStepPx + ramp, $"step {MaxSwayStep(image, 10, 20, 89, 79):F2} px");
    }

    [Fact]
    public void Build_OppositeArrowsSeam_SwayCancelsAndKeepsItsLength()
    {
        var set = new RegionSet([
            Box(0.1, 0.2, 0.5, 0.8, new RegionPoint(-0.12, 0)),
            Box(0.5, 0.2, 0.9, 0.8, new RegionPoint(0.12, 0)),
        ]);

        var image = WindField.Build(set, Bounds, Target);

        Assert.NotNull(image);
        // On the seam the two arrows cancel; the blue channel keeps the uncancelled length, so the shader can tell.
        var seam = CellAt(image, 50, 50);
        Assert.True(seam.Length < 0.1 * seam.Sway, $"length {seam.Length:F3} of {seam.Sway:F3}");
    }

    [Fact]
    public void Build_NarrowSoftEdge_FieldIsFlatAcrossTheOuterEdge()
    {
        // With no soft edge the mask switches the motion on right at the polygon's edge, so the field must not add a
        // ramp of its own there: the cells just outside carry the region's own values.
        var set = new RegionSet([Box(0.2, 0.2, 0.8, 0.8, new RegionPoint(-0.12, 0))], FeatherPct: 0);

        var image = WindField.Build(set, Bounds, Target);

        Assert.NotNull(image);
        var inside = CellAt(image, 20, 40);
        var outside = CellAt(image, 19, 40);
        Assert.Equal(inside, outside);
        Assert.Equal(0, MaxSwayStep(image, 18, 40, 22, 40), 4);
    }

    [Fact]
    public void Build_Travel_IsTheArrowOfASingleRegion()
    {
        var image = WindField.Build(new RegionSet([Box(0.2, 0.2, 0.8, 0.8, new RegionPoint(0.1, 0.1))]), new RectangleF(0, 0, 800, 400), new Size(800, 400));

        Assert.NotNull(image);
        Assert.Equal(2 / Math.Sqrt(5), image.Travel.X, 4);
        Assert.Equal(1 / Math.Sqrt(5), image.Travel.Y, 4);
    }

    [Fact]
    public void Build_Travel_FollowsTheLargerRegion()
    {
        // Gust fronts cross the whole scene one way, so their phase never jumps between regions: mostly the big region's way.
        var set = new RegionSet([
            Box(0.0, 0.0, 0.8, 0.8, new RegionPoint(-0.12, 0)),
            Box(0.85, 0.85, 1.0, 1.0, new RegionPoint(0, -0.12)),
        ]);

        var image = WindField.Build(set, Bounds, Target);

        Assert.NotNull(image);
        Assert.True(image.Travel.X < -0.95, $"travel {image.Travel}");
        Assert.Equal(1, image.Travel.Length(), 4);
    }

    [Fact]
    public void Build_Travel_OfOppositeEqualRegions_IsStillAUnitVector()
    {
        var set = new RegionSet([
            Box(0.1, 0.2, 0.5, 0.8, new RegionPoint(-0.12, 0)),
            Box(0.5, 0.2, 0.9, 0.8, new RegionPoint(0.12, 0)),
        ]);

        var image = WindField.Build(set, Bounds, Target);

        Assert.NotNull(image);
        Assert.Equal(1, image.Travel.Length(), 4);
    }

    [Fact]
    public void Build_MaxPeak_IsTheLargestRegionsPeak()
    {
        var set = new RegionSet([
            Box(0.1, 0.1, 0.4, 0.9, new RegionPoint(-0.12, 0)),
            Box(0.6, 0.1, 0.9, 0.9, new RegionPoint(0.3, 0)),
        ]);

        var image = WindField.Build(set, Bounds, Target);

        Assert.NotNull(image);
        Assert.Equal(0.3 * 0.18 * 400, image.MaxPeak, 3);
    }
}
