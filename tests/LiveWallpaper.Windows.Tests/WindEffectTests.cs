using System.Drawing;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Wind;
using LiveWallpaper.Media;
using LiveWallpaper.Rendering;

namespace LiveWallpaper.Windows.Tests;

public sealed class WindEffectTests
{
    private const double FrameSeconds = 1.0 / 60;
    private static readonly Size Target = new(960, 540);
    private static readonly RectangleF FullFrame = new(0, 0, Target.Width, Target.Height);
    private static readonly WindSettings Windy = new(Enabled: true, SwayPct: 100, GustsPct: 100, FlutterPct: 100);

    private const double RegionLeft = 1.0 / 3;
    private const double RegionRight = 2.0 / 3;
    private const double RegionTop = 0.1;
    private const double RegionBottom = 0.6;

    private static Region Box(double left, double top, double right, double bottom, RegionPoint flow) =>
        new([new(left, top), new(right, top), new(right, bottom), new(left, bottom)]) { Flow = flow };

    private static RegionSet MiddleThirdBlowingRight() =>
        new([Box(RegionLeft, RegionTop, RegionRight, RegionBottom, new RegionPoint(0.2, 0))], Invert: false, FeatherPct: 0);

    /// <summary>Vertical stripes of two dark colours, so a sideways sway moves visible edges.</summary>
    private static DecodedImage Stripes()
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var isFirst = (x / 4) % 2 == 0;
                var i = ((y * size) + x) * 4;
                pixels[i] = isFirst ? (byte)30 : (byte)90;
                pixels[i + 1] = isFirst ? (byte)60 : (byte)30;
                pixels[i + 2] = isFirst ? (byte)40 : (byte)20;
                pixels[i + 3] = 255;
            }
        }
        return new DecodedImage(size, size, size * 4, pixels);
    }

    private static byte[] Render(WindSettings? wind, double seconds = 0.5, RegionSet? regions = null, RectangleF? imageRect = null)
    {
        var rect = imageRect ?? FullFrame;
        using var gpu = GpuDevice.Create(useWarp: true);
        using var background = new ImageQuadRenderer(gpu);
        using var target = new OffscreenTarget(gpu, Target);
        using var scene = new WallpaperScene(gpu, background, gpu.CreateImageTexture(Stripes()), rect, rect);
        if (wind is not null)
        {
            var effect = new WindEffect(gpu, 7);
            effect.Apply(wind);
            scene.Effects.Add(effect);
        }
        if (regions is not null)
        {
            scene.SetRegions(EffectKind.Wind, regions);
        }
        var frames = (int)Math.Round(seconds / FrameSeconds);
        for (var i = 1; i <= frames; i++)
        {
            scene.Update(new FrameTime(FrameSeconds, i * FrameSeconds), Target);
        }
        scene.Render(target.View, Target);
        return target.ReadBack();
    }

    private static bool IsInside(RectangleF box, int x, int y, int margin) =>
        x >= box.Left - margin && x < box.Right + margin && y >= box.Top - margin && y < box.Bottom + margin;

    private static RectangleF OnTarget(RectangleF image, double left, double top, double right, double bottom) =>
        RectangleF.FromLTRB(
            (float)(image.X + (left * image.Width)), (float)(image.Y + (top * image.Height)),
            (float)(image.X + (right * image.Width)), (float)(image.Y + (bottom * image.Height)));

    private static int Differing(byte[] a, byte[] b, Func<int, int, bool> include)
    {
        var count = 0;
        for (var y = 0; y < Target.Height; y++)
        {
            for (var x = 0; x < Target.Width; x++)
            {
                if (!include(x, y))
                {
                    continue;
                }
                var i = ((y * Target.Width) + x) * 4;
                if (a[i] != b[i] || a[i + 1] != b[i + 1] || a[i + 2] != b[i + 2])
                {
                    count++;
                }
            }
        }
        return count;
    }

    private static int MaxChannelDifference(byte[] a, byte[] b, Func<int, int, bool> include)
    {
        var max = 0;
        for (var y = 0; y < Target.Height; y++)
        {
            for (var x = 0; x < Target.Width; x++)
            {
                if (!include(x, y))
                {
                    continue;
                }
                var i = ((y * Target.Width) + x) * 4;
                for (var c = 0; c < 3; c++)
                {
                    max = Math.Max(max, Math.Abs(a[i + c] - b[i + c]));
                }
            }
        }
        return max;
    }

    /// <summary>
    /// How far, on average, the vertical stripes inside a box moved between two frames, in pixels: the summed change over
    /// the summed horizontal gradient. Shifting an edge by d changes as much as d steps of its gradient, so the ratio is
    /// the mean shift while that stays below the stripe spacing (60 px here); a sub-pixel sway gives less than 1.
    /// </summary>
    private static double MeanStripeShift(byte[] before, byte[] after, Rectangle box)
    {
        long change = 0;
        long gradient = 0;
        for (var y = box.Top; y < box.Bottom; y++)
        {
            for (var x = box.Left; x < box.Right; x++)
            {
                var i = ((y * Target.Width) + x) * 4;
                for (var c = 0; c < 3; c++)
                {
                    change += Math.Abs(after[i + c] - before[i + c]);
                    if (x + 1 < box.Right)
                    {
                        gradient += Math.Abs(before[i + 4 + c] - before[i + c]);
                    }
                }
            }
        }
        return gradient == 0 ? 0 : (double)change / gradient;
    }

    [Fact]
    public void Wind_OutsideRegion_EqualsBackground()
    {
        WindowsOnly.Require();
        var background = Render(null);
        var region = OnTarget(FullFrame, RegionLeft, RegionTop, RegionRight, RegionBottom);

        var pixels = Render(Windy, regions: MiddleThirdBlowingRight());

        Assert.Equal(0, Differing(pixels, background, (x, y) => !IsInside(region, x, y, margin: 2)));
    }

    [Fact]
    public void Wind_InsideRegion_ChangesOverTime()
    {
        WindowsOnly.Require();
        var region = OnTarget(FullFrame, RegionLeft, RegionTop, RegionRight, RegionBottom);

        var early = Render(Windy, seconds: 0.5, regions: MiddleThirdBlowingRight());
        var late = Render(Windy, seconds: 1.3, regions: MiddleThirdBlowingRight());

        var changed = Differing(early, late, (x, y) => IsInside(region, x, y, margin: -2));
        Assert.True(changed >= 1000, $"only {changed} pixels changed");

        // The top of the tree visibly swings, not just shimmers: over 0.8 s the stripes in the region's upper third (where
        // the height weight is near 1) move several pixels on average. A CPU model of the shader puts this near 19 px.
        var upper = Rectangle.FromLTRB(
            (int)Math.Ceiling(region.Left) + 2, (int)Math.Ceiling(region.Top) + 3,
            (int)Math.Floor(region.Right) - 2, (int)Math.Floor(region.Top + (0.3f * region.Height)));
        var shift = MeanStripeShift(early, late, upper);
        Assert.True(shift >= 4, $"the stripes moved only {shift:F2} px on average");
    }

    [Fact]
    public void Wind_BottomRowOfRegion_DoesNotMove()
    {
        WindowsOnly.Require();
        var region = OnTarget(FullFrame, RegionLeft, RegionTop, RegionRight, RegionBottom);
        var bottom = (int)Math.Floor(region.Bottom);

        var early = Render(Windy, seconds: 0.5, regions: MiddleThirdBlowingRight());
        var late = Render(Windy, seconds: 1.3, regions: MiddleThirdBlowingRight());

        // The height weight is 0 at the bottom; within 1 of rounding, the two lowest rows are the same at both times.
        Assert.True(MaxChannelDifference(early, late, (x, y) => y >= bottom - 2 && y < bottom && x >= region.Left && x < region.Right) <= 1);
    }

    [Fact]
    public void Wind_NoRegions_DrawsNothing()
    {
        WindowsOnly.Require();

        Assert.Equal(Render(null), Render(Windy));
    }

    [Fact]
    public void Wind_NextToRegion_PixelsUnchanged()
    {
        WindowsOnly.Require();
        // A letterboxed photo with a feathered region on its left edge, blowing away from the edge (so it samples
        // past it), overlapped by a second region with another arrow.
        var image = new RectangleF(120, 0, 720, 540);
        var regions = new RegionSet(
            [Box(0, 0.1, 0.4, 0.6, new RegionPoint(0.2, 0)), Box(0.3, 0.3, 0.55, 0.8, new RegionPoint(0, -0.15))],
            Invert: false, FeatherPct: RegionSet.DefaultFeatherPct);
        var first = OnTarget(image, 0, 0.1, 0.4, 0.6);
        var second = OnTarget(image, 0.3, 0.3, 0.55, 0.8);
        var background = Render(null, imageRect: image);

        var pixels = Render(Windy, regions: regions, imageRect: image);

        Assert.Equal(0, Differing(pixels, background, (x, y) => !IsInside(first, x, y, margin: 2) && !IsInside(second, x, y, margin: 2)));
    }

    [Fact]
    public void Wind_OverlappingRegions_NoShearLineAtTheSeam()
    {
        WindowsOnly.Require();
        // A tree and, drawn after it, grass over its lower part, both blowing left with the default arrow. At the grass's
        // top edge (y = 0.6, inside the tree) the tree's small sway near its foot meets the grass's full sway.
        var arrow = new RegionPoint(-0.12 * Target.Height / Target.Width, 0);
        var regions = new RegionSet(
            [Box(0.35, 0.1, 0.65, 0.8, arrow), Box(0.05, 0.6, 0.95, 0.95, arrow)], Invert: false, FeatherPct: 0);
        var background = Render(null);
        var window = Rectangle.FromLTRB((int)(0.4 * Target.Width), (int)(0.45 * Target.Height), (int)(0.6 * Target.Width), (int)(0.75 * Target.Height));

        var worst = 0.0;
        foreach (var seconds in new[] { 0.5, 0.9, 1.3 })
        {
            var pixels = Render(Windy, seconds, regions);
            var previous = double.NaN;
            for (var y = window.Top; y < window.Bottom; y++)
            {
                var shift = MeanStripeShift(background, pixels, Rectangle.FromLTRB(window.Left, y, window.Right, y + 1));
                if (!double.IsNaN(previous))
                {
                    worst = Math.Max(worst, Math.Abs(shift - previous));
                }
                previous = shift;
            }
        }

        // Every row of the stripes is the same, so a row's mean shift changes from row to row only with the sway. Blended,
        // the sway changes at most 0.8 px per px at full Sway, gusts and rock (WindField.MaxSeamStepPx per 4 px cell), plus
        // about 0.3 from the height weight's own ramp; 1.5 leaves room for resampling. A CPU model of the shader puts it
        // near 0.35; the unblended field stepped about 4 px per row over the cell at the seam.
        Assert.True(worst <= 1.5, $"the mean shift jumped {worst:F2} px between neighbouring rows");
    }

    [Fact]
    public void Wind_IsAnimated_OnlyWhenEnabledWithRegions()
    {
        WindowsOnly.Require();
        using var gpu = GpuDevice.Create(useWarp: true);
        using var effect = new WindEffect(gpu, 7);
        effect.Apply(Windy);

        effect.SetGeometry(RegionSet.Empty, FullFrame, Target);
        var withoutRegions = effect.IsAnimated;
        effect.SetGeometry(MiddleThirdBlowingRight(), FullFrame, Target);
        var withRegions = effect.IsAnimated;
        effect.Apply(Windy with { Enabled = false });
        var disabled = effect.IsAnimated;

        Assert.Equal((false, true, false), (withoutRegions, withRegions, disabled));
    }

    [Fact]
    public void WindTexture_Update_UsesImageSize()
    {
        WindowsOnly.Require();
        using var gpu = GpuDevice.Create(useWarp: true);
        using var field = new WindTexture(gpu);

        field.Update(new WindImage(3, 2, new float[3 * 2 * 4], System.Numerics.Vector2.UnitX, 0));

        Assert.Equal(new Size(3, 2), field.PixelSize);
    }
}
