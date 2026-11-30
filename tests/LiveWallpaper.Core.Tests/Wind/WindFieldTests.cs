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

    private static (float Dx, float Dy, float Peak, float Height) At(WindImage image, int targetX, int targetY)
    {
        var i = (((targetY / WindField.Downscale) * image.Width) + (targetX / WindField.Downscale)) * 4;
        return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2], image.Pixels[i + 3]);
    }

    [Fact]
    public void Build_NoRegions_ReturnsNull()
    {
        Assert.Null(WindField.Build(new RegionSet([]), Bounds, Target));
    }

    [Fact]
    public void Build_ZeroOutsideRegions()
    {
        var image = WindField.Build(new RegionSet([Box(0.25, 0.25, 0.75, 0.75, new RegionPoint(0, 0.12))]), Bounds, Target);

        Assert.NotNull(image);
        Assert.Equal(100, image.Width);
        Assert.Equal(100, image.Height);
        Assert.Equal((0f, 0f, 0f, 0f), At(image, 20, 20));
        Assert.Equal((0f, 0f, 0f, 0f), At(image, 380, 380));
        Assert.NotEqual(0f, At(image, 200, 200).Peak);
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
        var overlap = At(image, 240, 240);
        Assert.Equal(-1f, overlap.Dx, 3);
        Assert.Equal(0f, overlap.Dy, 3);
        Assert.Equal(0.2f * 0.18f * 400f, overlap.Peak, 3);
        Assert.Equal(1f, At(image, 40, 40).Dy, 3);
    }

    [Fact]
    public void Build_DirectionIsUnitAndFollowsArrow()
    {
        // On a 2:1 image a normalized (0.1, 0.1) arrow points along (200, 100) on screen.
        var image = WindField.Build(new RegionSet([Box(0.2, 0.2, 0.8, 0.8, new RegionPoint(0.1, 0.1))]), new RectangleF(0, 0, 800, 400), new Size(800, 400));

        Assert.NotNull(image);
        var (dx, dy, _, _) = At(image, 400, 200);
        Assert.Equal(1.0, Math.Sqrt((dx * dx) + (dy * dy)), 4);
        Assert.Equal(2f, dx / dy, 3);
    }
}
