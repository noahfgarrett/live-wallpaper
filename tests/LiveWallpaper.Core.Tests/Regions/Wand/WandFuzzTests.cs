using System.Drawing;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Regions.Wand;

namespace LiveWallpaper.Core.Tests.Regions.Wand;

/// <summary>
/// Seeded random sequences of wand grabs: adds (some with Shift, some grown as on the wind tab, some limited to a
/// crop), removes and cleared selections, on Free and Flow editors. After every step the regions must be valid and
/// simple, and on Flow every region must keep an arrow; at the end, undo and redo must replay the history exactly.
/// </summary>
public sealed class WandFuzzTests
{
    private const int Px = 256;
    private const int Steps = 30;

    private static readonly PixelRect WholeImage = new(0, 0, Px, Px);
    private static readonly PixelRect Crop = new(Px / 8, 0, Px * 7 / 8, Px);

    public static TheoryData<int> Seeds => [.. Enumerable.Range(0, 96)];

    private enum Shape
    {
        Disc,
        Strip,
        SparseDisc,
        CheckeredDisc,
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void RandomGrabs_KeepRegionsValidSimpleAndUndoable(int seed)
    {
        var random = new Random(seed);
        var mode = seed % 2 == 0 ? RegionEditMode.Free : RegionEditMode.Flow;
        var editor = new RegionEditor(RegionSet.Empty, mode, imageAspect: 1, defaultFlow: new RegionPoint(0.05, 0));
        editor.SetView(new RegionView(new RectangleF(0, 0, Px, Px), new Size(Px, Px), 1));
        var history = new List<RegionSet> { editor.State };

        for (var step = 0; step < Steps; step++)
        {
            if (random.NextDouble() < 0.2)
            {
                editor.ClearSelection();
            }
            var request = RandomRequest(random, mode);

            editor.ApplyGrab(request);

            var state = editor.State;
            var where = $"seed {seed}, step {step}";
            Assert.True(state.IsValid, $"Invalid regions at {where}.");
            Assert.All(state.Regions, r => Assert.True(OutlineTracer.IsSimple(r.Points), $"A self-intersecting region at {where}."));
            if (mode == RegionEditMode.Flow)
            {
                Assert.All(state.Regions, r => Assert.NotNull(r.Flow));
            }
            if (!state.Equals(history[^1]))
            {
                history.Add(state);
            }
        }

        for (var i = history.Count - 2; i >= 0; i--)
        {
            editor.Undo();
            Assert.Equal(history[i], editor.State);
        }
        Assert.False(editor.CanUndo);
        for (var i = 1; i < history.Count; i++)
        {
            editor.Redo();
            Assert.Equal(history[i], editor.State);
        }
    }

    private static WandGrabRequest RandomRequest(Random random, RegionEditMode mode)
    {
        var shape = (Shape)random.Next(4);
        var cx = random.Next(Px);
        var cy = random.Next(Px);
        var radius = random.Next(3, 60);
        var grab = new PixelMask(Px, Px);
        for (var y = Math.Max(0, cy - radius); y < Math.Min(Px, cy + radius); y++)
        {
            for (var x = Math.Max(0, cx - radius); x < Math.Min(Px, cx + radius); x++)
            {
                var dx = x - cx;
                var dy = y - cy;
                var isInDisc = (dx * dx) + (dy * dy) <= radius * radius;
                grab[x, y] = shape switch
                {
                    Shape.Disc => isInDisc,
                    Shape.Strip => Math.Abs(dy) < Math.Max(2, radius / 6),
                    Shape.SparseDisc => isInDisc && random.NextDouble() < 0.6,
                    Shape.CheckeredDisc => isInDisc && ((x / 5) + (y / 5)) % 2 == 0,
                    _ => throw new ArgumentOutOfRangeException(nameof(random), shape, "Unknown shape."),
                };
            }
        }
        var isRemove = random.NextDouble() < 0.3;
        var isNewRegion = !isRemove && random.NextDouble() < 0.15;
        var growPx = !isRemove && mode == RegionEditMode.Flow && random.Next(3) == 0 ? 3 : 0;
        var limit = random.Next(4) == 0 ? Crop : WholeImage;
        return new WandGrabRequest(grab, new RegionPoint((cx + 0.5) / Px, (cy + 0.5) / Px), isRemove, isNewRegion, growPx, limit);
    }
}
