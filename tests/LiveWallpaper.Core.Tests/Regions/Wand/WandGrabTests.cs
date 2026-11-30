using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Regions.Wand;

namespace LiveWallpaper.Core.Tests.Regions.Wand;

public sealed class WandGrabTests
{
    private static WandImage Image(int width, int height, Func<int, int, (byte R, byte G, byte B)> colourAt)
    {
        var bgra = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = colourAt(x, y);
                var i = ((y * width) + x) * 4;
                bgra[i] = b;
                bgra[i + 1] = g;
                bgra[i + 2] = r;
                bgra[i + 3] = 255;
            }
        }
        return new WandImage(width, height, bgra);
    }

    private static PixelRect Whole(WandImage image) => new(0, 0, image.Width, image.Height);

    private static WandImage TwoHalves() =>
        Image(200, 100, (x, _) => x < 100 ? ((byte)100, (byte)100, (byte)100) : ((byte)110, (byte)100, (byte)100));

    [Fact]
    public void ThresholdFor_MapsSliderToChannelDifference()
    {
        Assert.Equal(0, WandGrab.ThresholdFor(0));
        Assert.Equal(38, WandGrab.ThresholdFor(30));
        Assert.Equal(128, WandGrab.ThresholdFor(100));
    }

    [Fact]
    public void Flood_GrabsTheDiscOnly()
    {
        var image = Image(200, 200, (x, y) =>
        {
            var dx = x - 100;
            var dy = y - 100;
            return (dx * dx) + (dy * dy) <= 2500 ? ((byte)255, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255);
        });
        var mask = new PixelMask(200, 200);

        WandGrab.Flood(image, 100, 100, 38, Whole(image), mask);

        var expected = Math.PI * 50 * 50;
        Assert.InRange(mask.Count, expected * 0.98, expected * 1.02);
        Assert.False(mask[5, 5]);
    }

    [Fact]
    public void Flood_ToleranceZeroGrabsExactColourOnly()
    {
        var image = TwoHalves();
        var mask = new PixelMask(200, 100);

        WandGrab.Flood(image, 10, 50, 0, Whole(image), mask);

        Assert.Equal(100 * 100, mask.Count);
        Assert.False(mask[150, 50]);
    }

    [Fact]
    public void Flood_HigherToleranceCrossesAGradientStep()
    {
        var image = TwoHalves();
        var mask = new PixelMask(200, 100);

        WandGrab.Flood(image, 10, 50, 10, Whole(image), mask);

        Assert.Equal(200 * 100, mask.Count);
    }

    // A disc of radius 100 on sky, speckled like snowy needles: a checkerboard of dark green and snow, each channel
    // off by up to ±10. Every 3 × 3 mean is a mix far from both colours; each colour is one 8-connected piece.
    private static WandImage SpeckledDisc()
    {
        var random = new Random(7);
        return Image(300, 300, (x, y) =>
        {
            var dx = x + 0.5 - 150;
            var dy = y + 0.5 - 150;
            if ((dx * dx) + (dy * dy) > 100 * 100)
            {
                return ((byte)120, (byte)160, (byte)210);
            }
            var (r, g, b) = (x + y) % 2 == 0 ? (30, 70, 35) : (235, 238, 240);
            return (Jitter(r, random), Jitter(g, random), Jitter(b, random));
        });
    }

    private static byte Jitter(int value, Random random) => (byte)Math.Clamp(value + random.Next(-10, 11), 0, 255);

    [Fact]
    public void Flood_OnASpeckledDisc_EveryClickGrabsItsColourAcrossTheDisc()
    {
        var image = SpeckledDisc();
        var clicks = new Random(11);
        var discArea = Math.PI * 100 * 100;

        for (var n = 0; n < 50;)
        {
            var x = clicks.Next(300);
            var y = clicks.Next(300);
            var dx = x + 0.5 - 150;
            var dy = y + 0.5 - 150;
            if ((dx * dx) + (dy * dy) > 95 * 95)
            {
                continue;
            }
            n++;
            var mask = new PixelMask(300, 300);

            WandGrab.Flood(image, x, y, WandGrab.ThresholdFor(WandTool.DefaultTolerancePct), Whole(image), mask);

            // One of the two colours: about half the disc.
            Assert.True(mask[x, y], $"Click {n} at ({x}, {y}) did not grab its own pixel.");
            Assert.InRange(mask.Count, discArea * 0.45, discArea * 0.55);
        }
    }

    [Fact]
    public void Flood_IsEightConnected()
    {
        // Two red squares that touch only at a corner.
        var image = Image(20, 20, (x, y) =>
            (x < 10 && y < 10) || (x >= 10 && y >= 10) ? ((byte)255, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255));
        var mask = new PixelMask(20, 20);

        WandGrab.Flood(image, 5, 5, 38, Whole(image), mask);

        Assert.Equal(200, mask.Count);
        Assert.True(mask[15, 15]);
        Assert.False(mask[15, 5]);
    }

    [Fact]
    public void Flood_StopsAtTheLimit()
    {
        var image = Image(200, 100, (_, _) => ((byte)50, (byte)50, (byte)50));
        var mask = new PixelMask(200, 100);

        WandGrab.Flood(image, 10, 10, 5, new PixelRect(0, 0, 100, 100), mask);

        Assert.Equal(100 * 100, mask.Count);
        Assert.False(mask[100, 50]);
    }

    [Fact]
    public void Flood_IsANoOpWhenTheSeedIsOutsideTheLimit()
    {
        var image = Image(200, 100, (_, _) => ((byte)50, (byte)50, (byte)50));
        var mask = new PixelMask(200, 100);

        WandGrab.Flood(image, 150, 10, 5, new PixelRect(0, 0, 100, 100), mask);

        Assert.Equal(0, mask.Count);
    }

    [Fact]
    public void SeedColour_AveragesTheNeighbourhood()
    {
        var image = Image(5, 5, (x, y) => x == 2 && y == 2 ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255));

        var (b, g, r) = WandGrab.SeedColour(image, 2, 2);

        Assert.Equal(227, b);
        Assert.Equal(227, g);
        Assert.Equal(227, r);
    }

    [Fact]
    public void SeedColour_ClipsAtTheImageEdge()
    {
        var image = Image(5, 5, (_, _) => ((byte)40, (byte)40, (byte)40));

        var (b, g, r) = WandGrab.SeedColour(image, 0, 0);

        Assert.Equal((40, 40, 40), (b, g, r));
    }

    [Fact]
    public void Stroke_AcrossTwoTouchingPatchesGrabsBoth()
    {
        var image = Image(100, 40, (x, _) => x < 50 ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)0, (byte)255));
        var stroke = new WandStroke(image, 20, Whole(image));

        for (var x = 5; x < 95; x += 4)
        {
            stroke.AddSample(x, 20);
        }

        Assert.Equal(100 * 40, stroke.Grab.Count);
    }

    [Fact]
    public void Stroke_FloodsThroughPixelsAnEarlierSampleGrabbed()
    {
        // Columns 0-39 grey 0 and 40-79 grey 15; columns 80-119 grey 30 above and below a white bar at rows 40-59.
        // With threshold 20 the first sample takes columns 0-79; the second, on the grey 30 above the bar, reaches
        // the grey 30 below it only through columns 40-79.
        var image = Image(120, 100, static (x, y) =>
        {
            byte grey = x < 40 ? (byte)0 : x < 80 ? (byte)15 : y is >= 40 and < 60 ? (byte)255 : (byte)30;
            return (grey, grey, grey);
        });
        var stroke = new WandStroke(image, 20, Whole(image));
        var separate = new PixelMask(120, 100);
        foreach (var (x, y) in new[] { (20, 50), (100, 20) })
        {
            var single = new PixelMask(120, 100);
            WandGrab.Flood(image, x, y, 20, Whole(image), single);
            separate.UnionWith(single);

            stroke.AddSample(x, y);
        }

        Assert.True(stroke.Grab[100, 80]);
        Assert.Equal(separate.Count, stroke.Grab.Count);
        Assert.True(separate.Bits.SequenceEqual(stroke.Grab.Bits));
    }

    [Fact]
    public void Flood_IntoAMaskOfAnotherSize_Throws()
    {
        var image = Image(20, 10, static (_, _) => ((byte)9, (byte)9, (byte)9));

        Assert.Throws<ArgumentException>(() => WandGrab.Flood(image, 5, 5, 10, Whole(image), new PixelMask(10, 20)));
    }

    [Fact]
    public void Stroke_IgnoresSamplesOutsideTheLimitOrImage()
    {
        var image = Image(100, 40, (_, _) => ((byte)9, (byte)9, (byte)9));
        var stroke = new WandStroke(image, 5, new PixelRect(0, 0, 50, 40));

        stroke.AddSample(80, 10);
        stroke.AddSample(-1, 10);
        stroke.AddSample(10, 99);

        Assert.Equal(0, stroke.Grab.Count);
    }

    [Fact]
    public void ClosingRadiusAndSpeckSize_ScaleWithTheWorkImage()
    {
        Assert.Equal(6, WandGrab.ClosingRadiusFor(2048, 1365));
        Assert.Equal(3, WandGrab.ClosingRadiusFor(1024, 768));
        Assert.Equal(1, WandGrab.ClosingRadiusFor(10, 10));
        Assert.Equal(1398, WandGrab.MinPiecePixels(2048, 1365));
        Assert.Equal(1, WandGrab.MinPiecePixels(1, 1));
    }

    [Fact]
    public void PixelRect_From_FloorsOriginAndCeilsExtentAndClamps()
    {
        var rect = PixelRect.From(new NormalizedRect(0.105, 0.255, 0.5, 1.2), 100, 100);

        Assert.Equal(new PixelRect(10, 25, 50, 100), rect);
    }

    [Fact]
    public void SamplePath_StepsEveryFourPixelsAndEndsAtTarget()
    {
        var path = WandStroke.SamplePath(new RegionPoint(0, 0), new RegionPoint(10, 0));

        Assert.Equal([new RegionPoint(4, 0), new RegionPoint(8, 0), new RegionPoint(10, 0)], path);
    }

    [Fact]
    public void SamplePath_ReturnsJustTheTargetWhenNotMoving()
    {
        var path = WandStroke.SamplePath(new RegionPoint(3, 3), new RegionPoint(3, 3));

        Assert.Equal([new RegionPoint(3, 3)], path);
    }
}
