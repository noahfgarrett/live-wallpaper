using System.Drawing;
using LiveWallpaper.Core.Lights;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Media;
using LiveWallpaper.Rendering;

namespace LiveWallpaper.Windows.Tests;

public sealed class LightsEffectTests
{
    private const double FrameSeconds = 1.0 / 60;
    private const byte Dark = 20;
    private static readonly Size Target = new(960, 540);
    private static readonly RectangleF FullFrame = new(0, 0, Target.Width, Target.Height);
    private static readonly LightsSettings Bright = new(Enabled: true, HowOftenPct: 100, IntensityPct: 100);

    // A dot photo: 240 × 135 texels shown at 4×, with a 2 × 2 white block centred on texel (120, 40).
    private const int DotImageWidth = 240;
    private const int DotImageHeight = 135;
    private const float DotX = 120f / DotImageWidth;
    private const float DotY = 40f / DotImageHeight;

    private static Bulb WhiteBulb(float x, float y, uint seed = 12345) => new(x, y, 0.01f, 1, 1, 1, seed);

    private static RegionSet WindBox() =>
        new([new Region([new(0.3, 0.2), new(0.7, 0.2), new(0.7, 0.8), new(0.3, 0.8)]) { Flow = new RegionPoint(0.2, 0) }],
            Invert: false, FeatherPct: 0);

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

    private static DecodedImage Uniform() => Image(4, 4, (_, _) => (Dark, Dark, Dark));

    private static DecodedImage Dot() =>
        Image(DotImageWidth, DotImageHeight, (x, y) => x is 119 or 120 && y is 39 or 40 ? ((byte)255, (byte)255, (byte)255) : (Dark, Dark, Dark));

    /// <summary>Colour stripes, so a darkening anywhere would show.</summary>
    private static DecodedImage Stripes() =>
        Image(64, 64, (x, _) => (x / 4) % 2 == 0 ? ((byte)200, (byte)40, (byte)90) : ((byte)10, (byte)230, (byte)60));

    /// <summary>A scene stepped at 60 fps; each <see cref="RenderAt"/> draws a whole frame and reads it back.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly GpuDevice _gpu;
        private readonly ImageQuadRenderer _background;
        private readonly OffscreenTarget _target;
        private int _frame;

        public Rig(DecodedImage image)
        {
            _gpu = GpuDevice.Create(useWarp: true);
            _background = new ImageQuadRenderer(_gpu);
            _target = new OffscreenTarget(_gpu, Target);
            Scene = new WallpaperScene(_gpu, _background, _gpu.CreateImageTexture(image), FullFrame, FullFrame);
        }

        public WallpaperScene Scene { get; }

        public LightsEffect AddLights(LightsSettings settings, LightList list)
        {
            var lights = new LightsEffect(_gpu, 0);
            lights.Apply(settings);
            lights.SetLights(list);
            Scene.Effects.Add(lights);
            return lights;
        }

        public void AddWind(WindSettings settings)
        {
            var wind = new WindEffect(_gpu, 7);
            wind.Apply(settings);
            Scene.Effects.Add(wind);
            Scene.SetRegions(EffectKind.Wind, WindBox());
        }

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

    private static int Gain(byte[] pixels, byte[] background, int x, int y)
    {
        var i = ((y * Target.Width) + x) * 4;
        return pixels[i] + pixels[i + 1] + pixels[i + 2] - background[i] - background[i + 1] - background[i + 2];
    }

    /// <summary>The brightness-weighted centre of everything brighter than the uniform dark photo.</summary>
    private static PointF CentreOfLight(byte[] pixels)
    {
        double sum = 0;
        double sx = 0;
        double sy = 0;
        for (var y = 0; y < Target.Height; y++)
        {
            for (var x = 0; x < Target.Width; x++)
            {
                var i = ((y * Target.Width) + x) * 4;
                var excess = pixels[i] + pixels[i + 1] + pixels[i + 2] - (3 * Dark);
                if (excess <= 0)
                {
                    continue;
                }
                sum += excess;
                sx += excess * (x + 0.5);
                sy += excess * (y + 0.5);
            }
        }
        Assert.True(sum > 0, "nothing is brighter than the photo");
        return new PointF((float)(sx / sum), (float)(sy / sum));
    }

    private static double Distance(PointF a, PointF b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    [Fact]
    public void Lights_NeverDarkerThanBackground()
    {
        WindowsOnly.Require();
        var random = new Random(3);
        var bulbs = new List<Bulb>();
        for (var i = 0; i < 60; i++)
        {
            bulbs.Add(new Bulb(random.NextSingle(), random.NextSingle(), 0.002f + (0.02f * random.NextSingle()),
                random.NextSingle(), random.NextSingle(), 1, (uint)random.Next()));
        }
        using var plain = new Rig(Stripes());
        var background = plain.RenderAt(0);
        using var rig = new Rig(Stripes());
        rig.AddLights(Bright, new LightList(bulbs));

        var darker = 0;
        for (var t = 0.25; t <= 3; t += 0.25)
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
    public void Lights_BrighterNearBulb_AtSomeTime()
    {
        WindowsOnly.Require();
        using var plain = new Rig(Uniform());
        var background = plain.RenderAt(0);
        using var rig = new Rig(Uniform());
        rig.AddLights(Bright, new LightList([WhiteBulb(0.5f, 0.5f)]));

        var bestGainAtBulb = 0;
        var farChanges = 0;
        for (var frame = 3; frame <= 180; frame += 3)
        {
            var pixels = rig.RenderAt(frame * FrameSeconds);
            bestGainAtBulb = Math.Max(bestGainAtBulb, Gain(pixels, background, 480, 270));
            farChanges += Gain(pixels, background, 480 + 150, 270) != 0 ? 1 : 0;
        }

        // A twinkle peak adds about 0.9 of white at the centre; between twinkles only the faint halo shows.
        Assert.True(bestGainAtBulb >= 300, $"best gain at the bulb was {bestGainAtBulb}");
        Assert.Equal(0, farChanges);
    }

    [Fact]
    public void Lights_NoBulbs_DrawsNothing()
    {
        WindowsOnly.Require();
        using var plain = new Rig(Stripes());
        var background = plain.RenderAt(0.5);
        using var rig = new Rig(Stripes());
        rig.AddLights(Bright, LightList.Empty);

        Assert.Equal(background, rig.RenderAt(0.5));
    }

    [Fact]
    public void Lights_Off_DrawsNothing()
    {
        WindowsOnly.Require();
        using var plain = new Rig(Stripes());
        var background = plain.RenderAt(0.5);
        using var rig = new Rig(Stripes());
        rig.AddLights(Bright with { Enabled = false }, new LightList([WhiteBulb(0.5f, 0.5f)]));

        Assert.Equal(background, rig.RenderAt(0.5));
    }

    [Fact]
    public void Lights_BulbInWindRegion_Moves()
    {
        WindowsOnly.Require();
        var windy = new WindSettings(Enabled: true, SwayPct: 100, GustsPct: 100, FlutterPct: 40);
        var bulb = new LightList([WhiteBulb(0.5f, 0.3f)]);
        using var calm = new Rig(Uniform());
        calm.AddLights(Bright, bulb);
        calm.AddWind(windy with { Enabled = false });
        using var rig = new Rig(Uniform());
        rig.AddLights(Bright, bulb);
        rig.AddWind(windy);

        var farthest = 0.0;
        foreach (var t in new[] { 0.5, 1.0, 1.5 })
        {
            var rest = CentreOfLight(calm.RenderAt(t));
            farthest = Math.Max(farthest, Distance(CentreOfLight(rig.RenderAt(t)), rest));
        }

        Assert.True(farthest >= 2, $"the bulb moved at most {farthest:F2} px");
    }

    [Theory]
    // Flutter off: its fine noise would smear the photo's dot rather than move it.
    [InlineData(50, 0, 1.5)]
    // Full sway with some flutter: the dot rocks tens of pixels, so evaluating the offset at the bulb's rest point instead
    // of where the photo's dot shows would miss by several pixels (WindShownAt in Lights.hlsl).
    [InlineData(100, 40, 2.0)]
    public void Lights_BulbInWindRegion_MovesWithThePhoto(double swayPct, double flutterPct, double tolerancePx)
    {
        WindowsOnly.Require();
        var windy = new WindSettings(Enabled: true, SwayPct: swayPct, GustsPct: 100, FlutterPct: flutterPct);
        using var photo = new Rig(Dot());
        photo.AddWind(windy);
        using var rig = new Rig(Uniform());
        rig.AddLights(Bright, new LightList([WhiteBulb(DotX, DotY)]));
        rig.AddWind(windy);

        var worst = 0.0;
        foreach (var t in new[] { 0.5, 1.0, 1.5 })
        {
            worst = Math.Max(worst, Distance(CentreOfLight(rig.RenderAt(t)), CentreOfLight(photo.RenderAt(t))));
        }

        Assert.True(worst <= tolerancePx, $"the bulb was {worst:F2} px from the photo's dot");
    }

    [Fact]
    public void Lights_IsAnimated_OnlyWhenOnWithBulbs()
    {
        WindowsOnly.Require();
        using var gpu = GpuDevice.Create(useWarp: true);
        using var lights = new LightsEffect(gpu, 0);
        lights.Apply(Bright);

        var withoutBulbs = lights.IsAnimated;
        lights.SetLights(new LightList([WhiteBulb(0.5f, 0.5f)]));
        var withBulbs = (lights.IsAnimated, lights.ActiveParticles);
        lights.Apply(Bright with { Enabled = false });
        var off = (lights.IsAnimated, lights.ActiveParticles);

        Assert.Equal((false, (true, 1), (false, 0)), (withoutBulbs, withBulbs, off));
    }
}
