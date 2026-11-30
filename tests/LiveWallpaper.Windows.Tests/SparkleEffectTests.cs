using System.Drawing;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Media;
using LiveWallpaper.Rendering;

namespace LiveWallpaper.Windows.Tests;

public sealed class SparkleEffectTests
{
    private const double FrameSeconds = 1.0 / 60;
    private static readonly Size Target = new(960, 540);
    private static readonly RectangleF FullFrame = new(0, 0, Target.Width, Target.Height);
    private static readonly SparkleSettings Full = new(Enabled: true, AmountPct: 100, BrightnessPct: 100);

    // Glints are brief (0.18 to 0.40 s in a 2 to 6 s cycle), so the tests look at several moments.
    private static readonly double[] Moments = [0.25, 0.75, 1.5, 2.5, 4.0];

    private const double RegionLeft = 0.3;
    private const double RegionRight = 0.7;
    private const double RegionTop = 0.25;
    private const double RegionBottom = 0.75;

    // Arms reach at most 9 px at 1080p (4.5 px here); the rest covers the mask's antialiased edge.
    private const int EdgeMargin = 8;

    private static DecodedImage Image(int width, int height, Func<int, int, (byte B, byte G, byte R)> colour)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (b, g, r) = colour(x, y);
                var i = ((y * width) + x) * 4;
                pixels[i] = b;
                pixels[i + 1] = g;
                pixels[i + 2] = r;
                pixels[i + 3] = 255;
            }
        }
        return new DecodedImage(width, height, width * 4, pixels);
    }

    /// <summary>Luminance about 0.24, under the 0.45 gate.</summary>
    private static DecodedImage Dark() => Image(4, 4, (_, _) => (60, 60, 60));

    /// <summary>Luminance about 0.78, over the 0.75 gate, with headroom so a glint shows before 255.</summary>
    private static DecodedImage Bright() => Image(4, 4, (_, _) => (200, 200, 200));

    /// <summary>Bright and dark colour stripes, so a darkening anywhere would show.</summary>
    private static DecodedImage Stripes() =>
        Image(64, 64, (x, _) => (x / 4) % 2 == 0 ? ((byte)230, (byte)210, (byte)190) : ((byte)10, (byte)230, (byte)60));

    private static RegionSet MiddleBox(bool invert) =>
        new([new Region([new(RegionLeft, RegionTop), new(RegionRight, RegionTop), new(RegionRight, RegionBottom), new(RegionLeft, RegionBottom)])],
            Invert: invert, FeatherPct: 0);

    /// <summary>A scene stepped at 60 fps; each <see cref="RenderAt"/> draws a whole frame and reads it back.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly GpuDevice _gpu;
        private readonly ImageQuadRenderer _background;
        private readonly OffscreenTarget _target;
        private int _frame;

        public Rig(DecodedImage image, SparkleSettings? sparkle = null, RegionSet? regions = null)
        {
            _gpu = GpuDevice.Create(useWarp: true);
            _background = new ImageQuadRenderer(_gpu);
            _target = new OffscreenTarget(_gpu, Target);
            Scene = new WallpaperScene(_gpu, _background, _gpu.CreateImageTexture(image), FullFrame, FullFrame);
            if (sparkle is not null)
            {
                var effect = new SparkleEffect(_gpu, 0);
                effect.Apply(sparkle);
                Scene.Effects.Add(effect);
            }
            if (regions is not null)
            {
                Scene.SetRegions(EffectKind.Sparkle, regions);
            }
        }

        public WallpaperScene Scene { get; }

        public byte[] RenderAt(double seconds)
        {
            var frames = (int)Math.Round(seconds / FrameSeconds);
            while (_frame < frames)
            {
                _frame++;
                Scene.Update(new FrameTime(FrameSeconds, _frame * FrameSeconds), Target);
            }
            Scene.Render(_target.View, Target);
            return _target.ReadBack();
        }

        public void Dispose()
        {
            Scene.Dispose();
            _target.Dispose();
            _background.Dispose();
            _gpu.Dispose();
        }
    }

    private static byte[] Background(DecodedImage image)
    {
        using var plain = new Rig(image);
        return plain.RenderAt(0);
    }

    private static bool IsInsideRegion(int x, int y, int margin) =>
        x >= (RegionLeft * Target.Width) - margin && x < (RegionRight * Target.Width) + margin
        && y >= (RegionTop * Target.Height) - margin && y < (RegionBottom * Target.Height) + margin;

    /// <summary>The frames at each of <see cref="Moments"/>, in order.</summary>
    private static List<byte[]> Frames(Rig rig) => [.. Moments.Select(rig.RenderAt)];

    /// <summary>Pixels where any colour channel differs from the background, summed over the frames.</summary>
    private static int Changed(List<byte[]> frames, byte[] background, Func<int, int, bool> include)
    {
        var count = 0;
        foreach (var pixels in frames)
        {
            for (var y = 0; y < Target.Height; y++)
            {
                for (var x = 0; x < Target.Width; x++)
                {
                    if (!include(x, y))
                    {
                        continue;
                    }
                    var i = ((y * Target.Width) + x) * 4;
                    if (pixels[i] != background[i] || pixels[i + 1] != background[i + 1] || pixels[i + 2] != background[i + 2])
                    {
                        count++;
                    }
                }
            }
        }
        return count;
    }

    [Fact]
    public void Sparkle_DarkImage_Nothing()
    {
        WindowsOnly.Require();
        var background = Background(Dark());
        using var rig = new Rig(Dark(), Full);
        var frames = Frames(rig);

        Assert.Equal(0, Changed(frames, background, (_, _) => true));
    }

    [Fact]
    public void Sparkle_BrightImage_HasGlints()
    {
        WindowsOnly.Require();
        var background = Background(Bright());
        using var rig = new Rig(Bright(), Full);

        var glintsSeen = 0;
        foreach (var t in Moments)
        {
            var pixels = rig.RenderAt(t);
            var brightened = 0;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i] + pixels[i + 1] + pixels[i + 2] - background[i] - background[i + 1] - background[i + 2] > 30)
                {
                    brightened++;
                }
            }
            glintsSeen += brightened >= 50 ? 1 : 0;
        }

        // About 2.5 % of the 14,400 cells glint at any moment at Amount 100, so every moment shows some.
        Assert.Equal(Moments.Length, glintsSeen);
    }

    [Fact]
    public void Sparkle_NeverDarkerThanBackground()
    {
        WindowsOnly.Require();
        var background = Background(Stripes());
        using var rig = new Rig(Stripes(), Full);

        var darker = 0;
        foreach (var t in Moments)
        {
            var pixels = rig.RenderAt(t);
            for (var i = 0; i < pixels.Length; i++)
            {
                if (pixels[i] < background[i])
                {
                    darker++;
                }
            }
        }

        Assert.Equal(0, darker);
    }

    [Fact]
    public void Sparkle_WithRegions_OnlyInside()
    {
        WindowsOnly.Require();
        var background = Background(Bright());
        using var rig = new Rig(Bright(), Full, MiddleBox(invert: false));
        var frames = Frames(rig);

        var outside = Changed(frames, background, (x, y) => !IsInsideRegion(x, y, EdgeMargin));
        var inside = Changed(frames, background, (x, y) => IsInsideRegion(x, y, -EdgeMargin));

        Assert.True(inside > 0 && outside == 0, $"{inside} changed inside, {outside} outside");
    }

    [Fact]
    public void Sparkle_WithInvertedRegions_OnlyOutside()
    {
        WindowsOnly.Require();
        var background = Background(Bright());
        using var rig = new Rig(Bright(), Full, MiddleBox(invert: true));
        var frames = Frames(rig);

        var outside = Changed(frames, background, (x, y) => !IsInsideRegion(x, y, EdgeMargin));
        var inside = Changed(frames, background, (x, y) => IsInsideRegion(x, y, -EdgeMargin));

        Assert.True(outside > 0 && inside == 0, $"{inside} changed inside, {outside} outside");
    }

    [Fact]
    public void Sparkle_Off_DrawsNothing()
    {
        WindowsOnly.Require();
        var background = Background(Bright());
        using var rig = new Rig(Bright(), Full with { Enabled = false });
        var frames = Frames(rig);

        Assert.Equal(0, Changed(frames, background, (_, _) => true));
    }

    [Fact]
    public void Sparkle_IsAnimated_OnlyWhenOn()
    {
        WindowsOnly.Require();
        using var gpu = GpuDevice.Create(useWarp: true);
        using var sparkle = new SparkleEffect(gpu, 0);

        var initially = sparkle.IsAnimated;
        sparkle.Apply(Full);
        var on = sparkle.IsAnimated;
        sparkle.Apply(Full with { Enabled = false });
        var off = sparkle.IsAnimated;

        Assert.Equal((false, true, false), (initially, on, off));
    }
}
