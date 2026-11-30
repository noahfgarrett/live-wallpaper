using System.Diagnostics;
using System.Drawing;
using LiveWallpaper.Core.Lights;
using LiveWallpaper.Core.Regions;

namespace LiveWallpaper.Core.Tests.Lights;

public sealed class LightFinderTests
{
    private const int Width = 800;
    private const int Height = 1080;

    private static readonly RegionSet WholeImage = new([Rect(0, 0, 1, 1)]);

    private static Region Rect(double left, double top, double right, double bottom) =>
        new([new(left, top), new(right, top), new(right, bottom), new(left, bottom)]);

    /// <summary>A dark vertical gradient (0.05 to 0.15) in BGRA.</summary>
    private sealed class TestImage
    {
        public TestImage(int width, int height)
        {
            W = width;
            H = height;
            Pixels = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            {
                var value = (byte)Math.Round((0.05 + (0.10 * y / height)) * 255);
                for (var x = 0; x < width; x++)
                {
                    Set(x, y, value, value, value);
                }
            }
        }

        public int W { get; }

        public int H { get; }

        public byte[] Pixels { get; }

        public int Stride => W * 4;

        public void Set(int x, int y, byte r, byte g, byte b)
        {
            var i = ((y * W) + x) * 4;
            Pixels[i] = b;
            Pixels[i + 1] = g;
            Pixels[i + 2] = r;
            Pixels[i + 3] = 255;
        }

        public void Disc(int cx, int cy, double radius, double value) => Disc(cx, cy, radius, value, value, value);

        public void Disc(int cx, int cy, double radius, double r, double g, double b)
        {
            var reach = (int)Math.Ceiling(radius);
            for (var y = Math.Max(0, cy - reach); y <= Math.Min(H - 1, cy + reach); y++)
            {
                for (var x = Math.Max(0, cx - reach); x <= Math.Min(W - 1, cx + reach); x++)
                {
                    if (((x - cx) * (x - cx)) + ((y - cy) * (y - cy)) <= radius * radius)
                    {
                        Set(x, y, (byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
                    }
                }
            }
        }

        /// <summary>A round bulb with a single bright centre and a soft edge (half-contrast radius about 1.8 px), blended in with max.</summary>
        public void SoftDot(int cx, int cy)
        {
            const double Sigma = 1.5;
            for (var y = cy - 6; y <= cy + 6; y++)
            {
                for (var x = cx - 6; x <= cx + 6; x++)
                {
                    var value = Math.Exp(-(((x - cx) * (x - cx)) + ((y - cy) * (y - cy))) / (2 * Sigma * Sigma));
                    var i = ((y * W) + x) * 4;
                    var level = (byte)Math.Max(Pixels[i], Math.Round(value * 255));
                    Set(x, y, level, level, level);
                }
            }
        }

        /// <summary>A flat glow: full brightness inside the radius, falling off over one pixel, blended in with max.</summary>
        public void SoftDisc(int cx, int cy, double radius)
        {
            var reach = (int)Math.Ceiling(radius) + 1;
            for (var y = cy - reach; y <= cy + reach; y++)
            {
                for (var x = cx - reach; x <= cx + reach; x++)
                {
                    var distance = Math.Sqrt(((x - cx) * (x - cx)) + ((y - cy) * (y - cy)));
                    var value = Math.Clamp(radius + 0.5 - distance, 0, 1);
                    var i = ((y * W) + x) * 4;
                    var level = (byte)Math.Max(Pixels[i], Math.Round(value * 255));
                    Set(x, y, level, level, level);
                }
            }
        }

        /// <summary>
        /// Snow in sunlight: a mid-bright (0.5) rectangle where a quarter of the pixels are bright specks with
        /// luminance 0.75 to 1.0, at random, from a fixed seed.
        /// </summary>
        public void Snow(int left, int top, int right, int bottom, int seed)
        {
            var random = new Random(seed);
            for (var y = top; y < bottom; y++)
            {
                for (var x = left; x < right; x++)
                {
                    var value = random.NextDouble() < 0.25 ? 0.75 + (0.25 * random.NextDouble()) : 0.5;
                    var level = (byte)Math.Round(value * 255);
                    Set(x, y, level, level, level);
                }
            }
        }

        /// <summary>Needles on a dark tree: every pixel of the rectangle gets a random luminance from 0.03 to 0.20.</summary>
        public void DarkTree(int left, int top, int right, int bottom, int seed)
        {
            var random = new Random(seed);
            for (var y = top; y < bottom; y++)
            {
                for (var x = left; x < right; x++)
                {
                    var level = (byte)Math.Round((0.03 + (0.17 * random.NextDouble())) * 255);
                    Set(x, y, level, level, level);
                }
            }
        }

        public LightList Find(RegionSet regions, double sensitivityPct) =>
            LightFinder.Find(Pixels, W, H, Stride, regions, sensitivityPct);
    }

    private static (double X, double Y) Px(Bulb bulb, int width, int height) => (bulb.X * width, bulb.Y * height);

    [Fact]
    public void Find_IsolatedDots_FoundAtTheirCentres()
    {
        var image = new TestImage(Width, Height);
        (int X, int Y)[] centres = [(100, 100), (300, 250), (600, 400), (200, 700), (500, 950)];
        foreach (var (x, y) in centres)
        {
            image.Disc(x, y, 2, 1.0);
        }

        var list = image.Find(WholeImage, 50);

        Assert.Equal(5, list.Bulbs.Count);
        foreach (var (x, y) in centres)
        {
            Assert.Contains(list.Bulbs, b =>
            {
                var (bx, by) = Px(b, Width, Height);
                return Math.Abs(bx - (x + 0.5)) <= 1 && Math.Abs(by - (y + 0.5)) <= 1;
            });
        }
    }

    [Fact]
    public void Find_BrightFlatArea_NotALight()
    {
        var image = new TestImage(Width, Height);
        for (var y = 300; y < 600; y++)
        {
            for (var x = 200; x < 500; x++)
            {
                image.Set(x, y, 242, 242, 242);
            }
        }

        Assert.Empty(image.Find(WholeImage, 50).Bulbs);
        Assert.Empty(image.Find(WholeImage, 100).Bulbs);
    }

    [Fact]
    public void Find_LargeBlob_OnlyAtHighSensitivity()
    {
        var image = new TestImage(Width, Height);
        image.Disc(400, 500, 10, 1.0);

        Assert.Empty(image.Find(WholeImage, 0).Bulbs);
        Assert.Single(image.Find(WholeImage, 100).Bulbs);
    }

    [Fact]
    public void Find_RowOfEightBulbsFourPixelsApart_AllFoundSeparately()
    {
        var image = new TestImage(Width, Height);
        for (var i = 0; i < 8; i++)
        {
            image.SoftDot(300 + (i * 4), 500);
        }

        var list = image.Find(WholeImage, 50);

        Assert.Equal(8, list.Bulbs.Count);
        for (var i = 0; i < 8; i++)
        {
            Assert.Contains(list.Bulbs, b =>
            {
                var (bx, by) = Px(b, Width, Height);
                return Math.Abs(bx - (300 + (i * 4) + 0.5)) <= 1 && Math.Abs(by - 500.5) <= 1;
            });
        }
        Assert.All(list.Bulbs, b => Assert.True(b.Radius * Height <= 3, $"radius {b.Radius * Height:F2} px"));
    }

    [Fact]
    public void Find_ChainOfSixBulbsAtLowSensitivity_AllFound()
    {
        var image = new TestImage(Width, Height);
        for (var i = 0; i < 6; i++)
        {
            image.SoftDot(300 + (i * 4), 500);
        }

        Assert.Equal(6, image.Find(WholeImage, 0).Bulbs.Count);
    }

    [Fact]
    public void Find_TwoBulbsThreePixelsApartWithADip_BothFound()
    {
        var image = new TestImage(Width, Height);
        image.Disc(400, 500, 0, 1.0);
        image.Disc(403, 500, 0, 1.0);
        image.Disc(401, 500, 0, 0.6);
        image.Disc(402, 500, 0, 0.6);

        Assert.Equal(2, image.Find(WholeImage, 50).Bulbs.Count);
    }

    [Fact]
    public void Find_SaturatedBulbsTwoPixelsApartAndStaggered_BothFound()
    {
        var image = new TestImage(Width, Height);
        image.Disc(397, 499, 1.5, 1.0);
        image.Disc(401, 501, 1.5, 1.0);

        var list = image.Find(WholeImage, 50);

        Assert.Equal(2, list.Bulbs.Count);
    }

    [Theory]
    [InlineData(4.5)]
    [InlineData(9)]
    public void Find_OversizedGlow_ExcludedAtLowSensitivityFoundAtHigh(double glowRadius)
    {
        var image = new TestImage(Width, Height);
        image.SoftDisc(400, 500, glowRadius);

        Assert.Empty(image.Find(WholeImage, 0).Bulbs);
        Assert.Single(image.Find(WholeImage, 100).Bulbs);
    }

    [Fact]
    public void Find_BigSaturatedBlockInA4kImage_Under600msAndNotALight()
    {
        var image = new TestImage(4096, 2304);
        for (var y = 800; y < 1000; y++)
        {
            for (var x = 1000; x < 1300; x++)
            {
                image.Set(x, y, 255, 255, 255);
            }
        }
        _ = image.Find(WholeImage, 100);

        var best = TimeSpan.MaxValue;
        LightList list = LightList.Empty;
        for (var run = 0; run < 3; run++)
        {
            var watch = Stopwatch.StartNew();
            list = image.Find(WholeImage, 100);
            watch.Stop();
            best = watch.Elapsed < best ? watch.Elapsed : best;
        }

        Assert.Empty(list.Bulbs);
        // A guard against a pathological slowdown on big saturated blocks, not a spec bound (spec §5.5's 250 ms is
        // Find_8Megapixels16Regions_Under250ms). The CI windows runner is up to ~10x slower than a dev machine here.
        Assert.True(best < TimeSpan.FromMilliseconds(600), $"best of 3 was {best.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public void Find_RespectsRegions()
    {
        var image = new TestImage(Width, Height);
        image.Disc(100, 500, 2, 1.0);
        image.Disc(700, 500, 2, 1.0);

        var list = image.Find(new RegionSet([Rect(0, 0, 0.5, 1)]), 50);

        var bulb = Assert.Single(list.Bulbs);
        Assert.True(bulb.X < 0.5);
    }

    [Fact]
    public void Find_NoRegions_Empty()
    {
        var image = new TestImage(Width, Height);
        image.Disc(100, 500, 2, 1.0);

        Assert.Same(LightList.Empty, image.Find(RegionSet.Empty, 50));
    }

    [Fact]
    public void Find_CapsAt4000_KeepingBrightest()
    {
        var image = new TestImage(1920, 1080);
        var brightCentres = new HashSet<(int, int)>();
        var index = 0;
        for (var y = 10; y < 1070; y += 12)
        {
            for (var x = 10; x < 1910; x += 12)
            {
                var isBright = index++ % 50 == 0;
                image.Disc(x, y, 1.5, isBright ? 1.0 : 0.8);
                if (isBright)
                {
                    brightCentres.Add((x, y));
                }
            }
        }

        var list = image.Find(WholeImage, 100);

        Assert.Equal(4000, list.Bulbs.Count);
        foreach (var (x, y) in brightCentres)
        {
            Assert.Contains(list.Bulbs, b =>
            {
                var (bx, by) = Px(b, 1920, 1080);
                return Math.Abs(bx - (x + 0.5)) <= 1.5 && Math.Abs(by - (y + 0.5)) <= 1.5;
            });
        }
    }

    /// <summary>
    /// Before the isolation ring test and the stricter Lmin, this patch gave 1447, 1680 and 1683 "lights" at
    /// sensitivity 0, 50 and 100. Now it gives 31, 3 and 1; at most 1/40 of the old count is allowed.
    /// </summary>
    [Theory]
    [InlineData(0, 1447)]
    [InlineData(50, 1680)]
    [InlineData(100, 1683)]
    public void Find_SpeckledSnow_AlmostNoLights(double sensitivityPct, int countBeforeRingTest)
    {
        var image = new TestImage(Width, Height);
        image.Snow(300, 400, 500, 600, 11);

        var list = image.Find(WholeImage, sensitivityPct);

        Assert.True(list.Bulbs.Count * 40 <= countBeforeRingTest, $"found {list.Bulbs.Count} lights in the snow at sensitivity {sensitivityPct}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    [InlineData(100)]
    public void Find_IsolatedBulbsOnADarkTree_AllFound(double sensitivityPct)
    {
        var image = new TestImage(Width, Height);
        image.DarkTree(100, 100, 700, 1000, 3);
        var centres = new List<(int X, int Y)>();
        for (var y = 160; y < 1000; y += 120)
        {
            for (var x = 160; x < 700; x += 140)
            {
                centres.Add((x + ((y / 120) % 2 * 50), y));
            }
        }
        foreach (var (x, y) in centres)
        {
            image.Disc(x, y, 1.5, 1.0);
        }

        var list = image.Find(WholeImage, sensitivityPct);

        Assert.Equal(centres.Count, list.Bulbs.Count);
        foreach (var (x, y) in centres)
        {
            Assert.Contains(list.Bulbs, b =>
            {
                var (bx, by) = Px(b, Width, Height);
                return Math.Abs(bx - (x + 0.5)) <= 1 && Math.Abs(by - (y + 0.5)) <= 1;
            });
        }
    }

    [Fact]
    public void Find_BulbsAtTheImageCorners_Found()
    {
        // Most of their isolation ring falls outside the image, which counts as dark.
        var image = new TestImage(Width, Height);
        image.Disc(2, 2, 1.5, 1.0);
        image.Disc(Width - 3, Height - 3, 1.5, 1.0);

        Assert.Equal(2, image.Find(WholeImage, 50).Bulbs.Count);
    }

    [Fact]
    public void Find_ClippedWhiteCoreInAWarmGlow_TakesTheGlowColour()
    {
        var image = new TestImage(Width, Height);
        image.Disc(400, 500, 3.5, 1.0, 0.7, 0.35);
        image.Disc(400, 500, 1.5, 1.0);

        var bulb = Assert.Single(image.Find(WholeImage, 50).Bulbs);

        Assert.Equal(1f, bulb.R, 3);
        Assert.True(bulb.G < 0.85f, $"G={bulb.G}");
        Assert.True(bulb.B < 0.6f, $"B={bulb.B}");
    }

    [Fact]
    public void Find_SameBulbSameSeed_AfterRegionsChange()
    {
        var image = new TestImage(Width, Height);
        image.Disc(100, 500, 2, 1.0);
        image.Disc(300, 200, 2, 1.0);

        var first = image.Find(WholeImage, 50);
        var second = image.Find(new RegionSet([Rect(0, 0, 0.6, 1)]), 50);

        Assert.Equal(2, first.Bulbs.Count);
        Assert.Equal(2, second.Bulbs.Count);
        foreach (var bulb in first.Bulbs)
        {
            var match = Assert.Single(second.Bulbs, b => Math.Abs(b.X - bulb.X) < 1e-4 && Math.Abs(b.Y - bulb.Y) < 1e-4);
            Assert.Equal(bulb.Seed, match.Seed);
        }
        Assert.NotEqual(first.Bulbs[0].Seed, first.Bulbs[1].Seed);
    }

    [Fact]
    public void Find_ColourIsNormalized()
    {
        // A pale amber (luminance 0.90, above Lmin 0.885 at sensitivity 50) disc big enough to fill the 7 × 7 colour window.
        var image = new TestImage(Width, Height);
        image.Disc(400, 500, 4.5, 1.0, 0.9, 0.6);

        var bulb = Assert.Single(image.Find(WholeImage, 50).Bulbs);

        Assert.Equal(1f, Math.Max(bulb.R, Math.Max(bulb.G, bulb.B)), 3);
        Assert.Equal(1f, bulb.R, 2);
        Assert.Equal(0.9f, bulb.G, 2);
        Assert.Equal(0.6f, bulb.B, 2);
    }

    [Fact]
    public void Find_8Megapixels16Regions_Under250ms()
    {
        const int w = 3264;
        const int h = 2448;
        var image = new TestImage(w, h);
        var random = new Random(7);
        for (var i = 0; i < 3000; i++)
        {
            image.Disc(random.Next(20, w - 20), random.Next(20, h - 20), 2, 0.9 + (random.NextDouble() * 0.1));
        }
        var regions = new List<Region>();
        for (var i = 0; i < 16; i++)
        {
            var left = 0.02 + ((i % 4) * 0.24);
            var top = 0.02 + ((i / 4) * 0.24);
            regions.Add(Rect(left, top, left + 0.2, top + 0.2));
        }
        var set = new RegionSet(regions);

        _ = image.Find(set, 50);
        var best = TimeSpan.MaxValue;
        for (var run = 0; run < 3; run++)
        {
            var watch = Stopwatch.StartNew();
            var list = image.Find(set, 50);
            watch.Stop();
            Assert.NotEmpty(list.Bulbs);
            best = watch.Elapsed < best ? watch.Elapsed : best;
        }

        Assert.True(best < TimeSpan.FromMilliseconds(250), $"best of 3 was {best.TotalMilliseconds:F0} ms");
    }

    [Theory]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(8000, 4000, 4096, 2048)]
    [InlineData(3000, 6000, 2048, 4096)]
    [InlineData(4096, 100, 4096, 100)]
    [InlineData(10000, 1, 4096, 1)]
    public void DetectionSize_CapsLongSideAt4096_NoUpscale(int w, int h, int expectedW, int expectedH)
    {
        Assert.Equal((expectedW, expectedH), LightFinder.DetectionSize(w, h));
    }

    [Fact]
    public void ToScreen_MapsThroughImageBounds()
    {
        var bulb = new Bulb(0.25f, 0.5f, 0.01f, 1, 1, 1, 0);

        var plain = LightFinder.ToScreen(bulb, new RectangleF(0, 0, 1000, 800));
        var center = LightFinder.ToScreen(bulb, new RectangleF(-200, -100, 2000, 1600));

        Assert.Equal(new RectangleF(250, 400, 8, 0), plain);
        Assert.Equal(new RectangleF(300, 700, 16, 0), center);
    }
}
