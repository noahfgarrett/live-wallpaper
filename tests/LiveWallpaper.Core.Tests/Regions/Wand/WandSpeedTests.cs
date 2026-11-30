using System.Diagnostics;
using System.Drawing;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Regions.Wand;

namespace LiveWallpaper.Core.Tests.Regions.Wand;

/// <summary>
/// The wand's speed budget on a full-size work image: one click (flood, shaping, outline) within 100 ms and one
/// brush-sample flood within 16 ms in Release. CI machines vary, so the tests allow 3× that. Each case is run
/// three times to warm up, then five times; the median counts. They run alone (<see cref="WandSpeedCollection"/>) so other
/// test classes don't compete for the CPU.
/// </summary>
[Collection(WandSpeedCollection.Name)]
public sealed class WandSpeedTests(ITestOutputHelper output)
{
#if DEBUG
    private const string? SkipInDebug = "Speed budgets hold for Release builds only.";
#else
    private const string? SkipInDebug = null;
#endif

    private const int Width = 2048;
    private const int Height = 1365;
    private const int WarmUps = 3;
    private const int Runs = 5;
    private const double ClickBudgetMs = 3 * 100;
    private const double BrushSampleBudgetMs = 3 * 16;

    // Screen pixels are work pixels.
    private static readonly RegionView View = new(new RectangleF(0, 0, Width, Height), new Size(Width, Height), 1);

    private static readonly (byte R, byte G, byte B) Sky = (90, 150, 220);
    private static readonly (byte R, byte G, byte B) Ground = (70, 110, 40);
    private static readonly (byte R, byte G, byte B) Gold = (210, 170, 60);
    private static readonly (byte R, byte G, byte B) Dark = (30, 30, 35);

    // A hand-edited outline: off-grid coordinates, clockwise on screen, within x 0.15-0.75, y 0.12-0.86.
    private static readonly RegionPoint[] HandEdited =
    [
        new(0.20, 0.15), new(0.35, 0.12), new(0.52, 0.14), new(0.68, 0.18), new(0.74, 0.33), new(0.72, 0.50),
        new(0.75, 0.66), new(0.66, 0.83), new(0.48, 0.86), new(0.31, 0.82), new(0.18, 0.66), new(0.15, 0.40),
    ];

    // Colours vary by up to ±12 per channel, well inside the default threshold of 38.
    private static WandImage NoisyImage(Func<int, int, (byte R, byte G, byte B)> colourAt)
    {
        var random = new Random(1234);
        var bgra = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var (r, g, b) = colourAt(x, y);
                var i = ((y * Width) + x) * 4;
                bgra[i] = Noisy(b, random);
                bgra[i + 1] = Noisy(g, random);
                bgra[i + 2] = Noisy(r, random);
                bgra[i + 3] = 255;
            }
        }
        return new WandImage(Width, Height, bgra);
    }

    private static byte Noisy(byte value, Random random) => (byte)Math.Clamp(value + random.Next(-12, 13), 0, 255);

    // Whether the pixel is inside a blob of the given mean radii whose edge wobbles with the angle.
    private static bool InRaggedBlob(int x, int y, double cx, double cy, double rx, double ry)
    {
        var dx = (x + 0.5 - cx) / rx;
        var dy = (y + 0.5 - cy) / ry;
        var angle = Math.Atan2(dy, dx);
        var edge = 1 + (0.05 * Math.Sin(7 * angle)) + (0.02 * Math.Sin(23 * angle));
        return (dx * dx) + (dy * dy) <= edge * edge;
    }

    // A gold blob about 900 px across on sky.
    private static WandImage BlobImage() =>
        NoisyImage(static (x, y) => InRaggedBlob(x, y, 1024, 682, 450, 450) ? Gold : Sky);

    // A gold blob covering about 45 % of the image.
    private static WandImage LargeBlobImage() =>
        NoisyImage(static (x, y) => InRaggedBlob(x, y, 1024, 682, 760, 530) ? Gold : Sky);

    // Sky over a wavy horizon at about three quarters down, with trees poking up and a few birds in the sky.
    private static WandImage SkyImage() => NoisyImage(static (x, y) =>
    {
        var horizon = 1000 + (60 * Math.Sin(x / 90.0)) + (25 * Math.Sin(x / 23.0));
        if (y >= horizon)
        {
            return Ground;
        }
        if (InRaggedBlob(x, y, 300, 900, 120, 260) || InRaggedBlob(x, y, 1500, 850, 160, 300) || InRaggedBlob(x, y, 1800, 950, 90, 180))
        {
            return Ground;
        }
        if (InRaggedBlob(x, y, 700, 250, 12, 6) || InRaggedBlob(x, y, 1100, 180, 15, 7) || InRaggedBlob(x, y, 1300, 320, 10, 5))
        {
            return Dark;
        }
        return Sky;
    });

    // A gold disc of radius 600 px in the middle, on sky.
    private static WandImage DiscImage() => NoisyImage(static (x, y) =>
    {
        var dx = x + 0.5 - 1024;
        var dy = y + 0.5 - 682;
        return (dx * dx) + (dy * dy) <= 600 * 600 ? Gold : Sky;
    });

    // The hand-edited outline fitted into a normalized box.
    private static Region HandEditedIn(double left, double top, double right, double bottom) =>
        new([.. HandEdited.Select(p => new RegionPoint(
            left + ((p.X - 0.15) / 0.60 * (right - left)),
            top + ((p.Y - 0.12) / 0.74 * (bottom - top))))]);

    // 16 hand-edited regions in a 4 × 4 grid around the middle of the image.
    private static Region[] SixteenRegions()
    {
        var regions = new List<Region>();
        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                var left = 0.15 + (column * 0.175);
                var top = 0.12 + (row * 0.19);
                regions.Add(HandEditedIn(left + 0.01, top + 0.01, left + 0.165, top + 0.18));
            }
        }
        return [.. regions];
    }

    private static WandTool OnTool(WandImage image)
    {
        var tool = new WandTool();
        tool.SetImage(image);
        tool.Toggle();
        return tool;
    }

    private static RegionPoint AtPixel(int x, int y) => new(x + 0.5, y + 0.5);

    // The median time of the timed part, after the warm-up runs. `arrange` sets up untimed and returns the timed part.
    private static (double MedianMs, double[] RunsMs) Measure(Func<Action> arrange)
    {
        for (var i = 0; i < WarmUps; i++)
        {
            arrange()();
        }
        var runs = new double[Runs];
        for (var i = 0; i < Runs; i++)
        {
            var act = arrange();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var watch = Stopwatch.StartNew();
            act();
            runs[i] = watch.Elapsed.TotalMilliseconds;
        }
        var sorted = runs.Order().ToArray();
        return (sorted[Runs / 2], runs);
    }

    // Times BeginStroke + EndStroke + ApplyGrab for one click on a fresh editor each run.
    private (GrabOutcome Outcome, RegionEditor Editor) MeasureClick(
        string name, WandImage image, Func<Region[]> regions, RegionPoint screen, bool isRemove)
    {
        GrabOutcome? outcome = null;
        RegionEditor? editor = null;
        var (median, runs) = Measure(() =>
        {
            var tool = OnTool(image);
            var fresh = new RegionEditor(new RegionSet(regions()));
            editor = fresh;
            return () =>
            {
                tool.BeginStroke(View, NormalizedRect.Unit, screen, isRemove, isNewRegion: false);
                var request = tool.EndStroke(isWindTab: false) ?? throw new InvalidOperationException("The click made no stroke.");
                outcome = fresh.ApplyGrab(request);
            };
        });
        output.WriteLine($"[wand-speed] case={name} medianMs={median:F1} runsMs={string.Join(",", runs.Select(r => r.ToString("F1")))}");
        Assert.True(median <= ClickBudgetMs, $"{name}: median {median:F1} ms over {ClickBudgetMs} ms (runs {string.Join(", ", runs.Select(r => r.ToString("F1")))})");
        return (outcome ?? throw new InvalidOperationException("No run happened."), editor ?? throw new InvalidOperationException("No run happened."));
    }

    [Fact(Skip = SkipInDebug)]
    public void Click_On2048Image_CompletesWithinBudget()
    {
        var (outcome, editor) = MeasureClick("blob-new-region", BlobImage(), static () => [], AtPixel(1024, 682), isRemove: false);

        Assert.IsType<GrabOutcome.Applied>(outcome);
        Assert.Single(editor.State.Regions);
    }

    [Fact(Skip = SkipInDebug)]
    public void ClickAddingMostOfTheImageToAHandEditedRegion_CompletesWithinBudget()
    {
        // The region sits on the blob's left side; the click inside it grabs the whole blob into it.
        var region = HandEditedIn(0.05, 0.2, 0.45, 0.8);
        var (outcome, editor) = MeasureClick("add-45pct-to-region", LargeBlobImage(), () => [region], AtPixel(614, 682), isRemove: false);

        Assert.IsType<GrabOutcome.Applied>(outcome);
        Assert.Single(editor.State.Regions);
        Assert.NotEqual(region.Points, editor.State.Regions[0].Points);
    }

    [Fact(Skip = SkipInDebug)]
    public void ClickOnTheSky_CompletesWithinBudget()
    {
        var (outcome, editor) = MeasureClick("sky", SkyImage(), static () => [], AtPixel(1024, 200), isRemove: false);

        Assert.IsType<GrabOutcome.Applied>(outcome);
        Assert.Single(editor.State.Regions);
    }

    [Fact(Skip = SkipInDebug)]
    public void RemovingADiscFromSixteenRegions_CompletesWithinBudget()
    {
        var regions = SixteenRegions();
        var (outcome, editor) = MeasureClick("remove-disc-16-regions", DiscImage(), () => regions, AtPixel(1024, 682), isRemove: true);

        Assert.IsType<GrabOutcome.Applied>(outcome);
        // Every region overlapped the disc: none is left as it was.
        Assert.DoesNotContain(editor.State.Regions, r => regions.Any(original => original.Points.SequenceEqual(r.Points)));
    }

    [Fact(Skip = SkipInDebug)]
    public void BrushSample_On2048Image_CompletesWithinBudget()
    {
        var image = BlobImage();
        var limit = new PixelRect(0, 0, Width, Height);
        var threshold = WandGrab.ThresholdFor(WandTool.DefaultTolerancePct);
        WandStroke? stroke = null;
        var (median, runs) = Measure(() =>
        {
            var fresh = new WandStroke(image, threshold, limit);
            stroke = fresh;
            return () => fresh.AddSample(1024, 682);
        });
        output.WriteLine($"[wand-speed] case=brush-sample medianMs={median:F1} runsMs={string.Join(",", runs.Select(r => r.ToString("F1")))}");

        Assert.True(median <= BrushSampleBudgetMs, $"brush sample: median {median:F1} ms over {BrushSampleBudgetMs} ms (runs {string.Join(", ", runs.Select(r => r.ToString("F1")))})");
        // The flood took the blob, about π × 450² pixels.
        Assert.InRange(stroke?.Grab.Count ?? 0, 550_000, 720_000);
    }
}

/// <summary>Timing tests that run with no other test in parallel.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WandSpeedCollection
{
    public const string Name = "Wand speed";
}
