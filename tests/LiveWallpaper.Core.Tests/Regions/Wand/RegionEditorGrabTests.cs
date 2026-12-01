using System.Drawing;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Regions.Wand;

namespace LiveWallpaper.Core.Tests.Regions.Wand;

public sealed class RegionEditorGrabTests
{
    // Work image side in pixels: closing radius 2, specks below 132 pixels.
    private const int Px = 512;

    private static readonly RegionView FullView = new(new RectangleF(0, 0, 1000, 1000), new Size(1000, 1000), 1);

    private static readonly RegionPoint RegionFlow = new(0.05, 0.1);

    // A hand-edited outline: off-grid coordinates, clockwise on screen.
    private static readonly RegionPoint[] HandEdited =
    [
        new(0.20, 0.15), new(0.35, 0.12), new(0.52, 0.14), new(0.68, 0.18), new(0.74, 0.33), new(0.72, 0.50),
        new(0.75, 0.66), new(0.66, 0.83), new(0.48, 0.86), new(0.31, 0.82), new(0.18, 0.66), new(0.15, 0.40),
    ];

    private static PixelMask Disc(double cx, double cy, double radius)
    {
        var mask = new PixelMask(Px, Px);
        for (var y = 0; y < Px; y++)
        {
            for (var x = 0; x < Px; x++)
            {
                var dx = x + 0.5 - cx;
                var dy = y + 0.5 - cy;
                mask[x, y] = (dx * dx) + (dy * dy) <= radius * radius;
            }
        }
        return mask;
    }

    // Right and bottom exclusive.
    private static PixelMask Box(int left, int top, int right, int bottom)
    {
        var mask = new PixelMask(Px, Px);
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                mask[x, y] = true;
            }
        }
        return mask;
    }

    private static PixelMask Union(params PixelMask[] masks)
    {
        var union = new PixelMask(Px, Px);
        foreach (var mask in masks)
        {
            union.UnionWith(mask);
        }
        return union;
    }

    private static Region Square(double left, double top, double right, double bottom, RegionPoint? flow = null) =>
        new([new(left, top), new(right, top), new(right, bottom), new(left, bottom)]) { Flow = flow };

    private static RegionEditor Editor(RegionEditMode mode, params Region[] regions)
    {
        var editor = new RegionEditor(new RegionSet(regions), mode, defaultFlow: new RegionPoint(-0.1, 0));
        editor.SetView(FullView);
        return editor;
    }

    private static void Select(RegionEditor editor, RegionPoint image)
    {
        editor.PointerDown(new RegionPoint(image.X * 1000, image.Y * 1000));
        editor.PointerUp();
    }

    private static RegionPoint AtPx(double x, double y) => new(x / Px, y / Px);

    private static readonly PixelRect WholeImage = new(0, 0, Px, Px);

    private static WandGrabRequest Add(PixelMask grab, RegionPoint start, bool isNewRegion = false, int growPx = 0, PixelRect? limit = null) =>
        new(grab, start, IsRemove: false, isNewRegion, growPx, limit ?? WholeImage);

    private static WandGrabRequest Remove(PixelMask grab, RegionPoint start) => new(grab, start, IsRemove: true, IsNewRegion: false, GrowPx: 0, WholeImage);

    private static double Area(Region region)
    {
        var sum = 0.0;
        for (var i = 0; i < region.Points.Count; i++)
        {
            var a = region.Points[i];
            var b = region.Points[(i + 1) % region.Points.Count];
            sum += (a.X * b.Y) - (b.X * a.Y);
        }
        return Math.Abs(sum / 2);
    }

    private static (double Left, double Top, double Right, double Bottom) BoundsPx(Region region) => (
        region.Points.Min(p => p.X) * Px,
        region.Points.Min(p => p.Y) * Px,
        region.Points.Max(p => p.X) * Px,
        region.Points.Max(p => p.Y) * Px);

    // Every expected corner appears with identical coordinates, met in the same cyclic order.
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

    [Fact]
    public void GrabTouchingNothing_AddsARegionWithTheDefaultFlow()
    {
        var editor = Editor(RegionEditMode.Flow);

        var outcome = editor.ApplyGrab(Add(Disc(256, 256, 40), new(0.5, 0.5)));

        Assert.Equal(new GrabOutcome.Applied(WasFullySimplified: false, HitRegionLimit: false), outcome);
        var region = Assert.Single(editor.State.Regions);
        Assert.Equal(new RegionPoint(-0.1, 0), region.Flow);
        Assert.Equal(0, editor.SelectedRegion);
        Assert.InRange(Area(region), Math.PI * 40 * 40 / (Px * Px) * 0.97, Math.PI * 40 * 40 / (Px * Px) * 1.03);
    }

    [Fact]
    public void GrabTouchingNothing_InFreeMode_HasNoFlow()
    {
        var editor = Editor(RegionEditMode.Free);

        editor.ApplyGrab(Add(Disc(256, 256, 40), new(0.5, 0.5)));

        Assert.Null(Assert.Single(editor.State.Regions).Flow);
    }

    [Fact]
    public void GrabTouchingTheSelectedRegion_JoinsItAndKeepsItsFlow()
    {
        var original = Square(0.2, 0.2, 0.4, 0.4, RegionFlow);
        var editor = Editor(RegionEditMode.Flow, original);
        Select(editor, new(0.3, 0.3));

        var outcome = editor.ApplyGrab(Add(Disc(0.45 * Px, 0.3 * Px, 30), new(0.5, 0.3)));

        Assert.IsType<GrabOutcome.Applied>(outcome);
        var region = Assert.Single(editor.State.Regions);
        Assert.Equal(RegionFlow, region.Flow);
        Assert.True(Area(region) > Area(original) + 0.005, $"Area {Area(region)} did not grow from {Area(original)}.");
        Assert.Equal(0, editor.SelectedRegion);
    }

    [Fact]
    public void GrabStartingInsideAnotherRegion_JoinsThatOne()
    {
        var a = Square(0.1, 0.1, 0.3, 0.3);
        var b = Square(0.6, 0.1, 0.8, 0.3);
        var editor = Editor(RegionEditMode.Free, a, b);
        Select(editor, new(0.2, 0.2));

        // A strip from inside B to across A's right edge.
        editor.ApplyGrab(Add(Box(128, 77, 358, 128), new(0.65, 0.2)));

        Assert.Equal(2, editor.State.Regions.Count);
        Assert.Equal(a, editor.State.Regions[0]);
        Assert.True(Area(editor.State.Regions[1]) > Area(b) + 0.01);
        Assert.Equal(1, editor.SelectedRegion);
    }

    [Fact]
    public void ShiftGrab_AlwaysMakesANewRegion()
    {
        var original = Square(0.2, 0.2, 0.4, 0.4);
        var editor = Editor(RegionEditMode.Free, original);
        Select(editor, new(0.3, 0.3));

        editor.ApplyGrab(Add(Disc(0.4 * Px, 0.3 * Px, 30), new(0.3, 0.3), isNewRegion: true));

        Assert.Equal(2, editor.State.Regions.Count);
        Assert.Equal(original, editor.State.Regions[0]);
        Assert.Equal(1, editor.SelectedRegion);
    }

    [Fact]
    public void GrabTouchingAnUnselectedRegion_JoinsTheTopmost()
    {
        var lower = Square(0.2, 0.2, 0.5, 0.5);
        var upper = Square(0.4, 0.4, 0.7, 0.7);
        var editor = Editor(RegionEditMode.Free, lower, upper);

        // A strip down from where the two overlap, starting below both.
        editor.ApplyGrab(Add(Box(215, 230, 246, 461), new(0.45, 0.85)));

        Assert.Equal(lower, editor.State.Regions[0]);
        Assert.True(BoundsPx(editor.State.Regions[1]).Bottom >= 460);
        Assert.Equal(1, editor.SelectedRegion);
    }

    [Fact]
    public void AddGrabTouchingSeveralRegions_EachPieceJoinsTheRegionItTouches()
    {
        var a = Square(0.1, 0.1, 0.3, 0.3);
        var b = Square(0.6, 0.1, 0.8, 0.3);
        var editor = Editor(RegionEditMode.Free, a, b);
        Select(editor, new(0.2, 0.2));
        var before = editor.State;

        // One disc on A's right edge (where the click was), one on B's right edge, one on empty ground.
        var grab = Union(Disc(0.33 * Px, 0.2 * Px, 20), Disc(0.82 * Px, 0.2 * Px, 20), Disc(256, 400, 20));
        var outcome = editor.ApplyGrab(Add(grab, AtPx(0.33 * Px, 0.2 * Px)));

        // A and B both grow, B keeping its corners; the disc on empty ground becomes a region; A stays selected.
        Assert.Equal(new GrabOutcome.Applied(WasFullySimplified: false, HitRegionLimit: false), outcome);
        Assert.Equal(3, editor.State.Regions.Count);
        Assert.True(BoundsPx(editor.State.Regions[0]).Right > (0.33 * Px) + 15);
        Assert.True(BoundsPx(editor.State.Regions[1]).Right > (0.82 * Px) + 15);
        AssertKeptInCyclicOrder(editor.State.Regions[1].Points, b.Points);
        var added = BoundsPx(editor.State.Regions[2]);
        Assert.InRange((added.Left + added.Right) / 2, 254, 258);
        Assert.InRange((added.Top + added.Bottom) / 2, 398, 402);
        Assert.Equal(0, editor.SelectedRegion);
        // One undo step for all of it.
        editor.Undo();
        Assert.Equal(before, editor.State);
    }

    [Fact]
    public void AnExtraPieceJustShortOfARegion_JoinsIt()
    {
        var a = Square(0.1, 0.1, 0.3, 0.3);
        var b = Square(0.6, 0.1, 0.8, 0.3, RegionFlow);
        var editor = Editor(RegionEditMode.Flow, a, b);

        // The second disc ends 2 px short of B's right edge (x 409.6), within twice the closing radius.
        var grab = Union(Disc(0.33 * Px, 0.2 * Px, 20), Disc(409.6 + 2 + 20, 0.2 * Px, 20));
        editor.ApplyGrab(Add(grab, new(0.2, 0.2)));

        Assert.Equal(2, editor.State.Regions.Count);
        Assert.True(BoundsPx(editor.State.Regions[1]).Right > 409.6 + 35, $"B reaches only {BoundsPx(editor.State.Regions[1]).Right}.");
        Assert.Equal(RegionFlow, editor.State.Regions[1].Flow);
    }

    [Fact]
    public void AnExtraPieceTouchingTwoRegions_JoinsTheTopmost()
    {
        var a = Square(0.1, 0.1, 0.3, 0.3);
        var lower = Square(0.5, 0.5, 0.7, 0.7);
        var upper = Square(0.6, 0.6, 0.8, 0.8);
        var editor = Editor(RegionEditMode.Free, a, lower, upper);

        // The second disc sits where the two overlapping squares' right and bottom edges cross.
        var grab = Union(Disc(0.33 * Px, 0.2 * Px, 20), Disc(0.7 * Px, 0.6 * Px, 20));
        editor.ApplyGrab(Add(grab, new(0.2, 0.2)));

        Assert.Equal(3, editor.State.Regions.Count);
        Assert.Equal(lower, editor.State.Regions[1]);
        Assert.NotEqual(upper, editor.State.Regions[2]);
        Assert.True(BoundsPx(editor.State.Regions[2]).Top < (0.6 * Px) - 15);
    }

    [Fact]
    public void RemoveStripAcrossARegion_SplitsItAndCopiesFlow()
    {
        var editor = Editor(RegionEditMode.Flow, Square(0.2, 0.2, 0.8, 0.8, RegionFlow));

        var outcome = editor.ApplyGrab(Remove(Box(230, 0, 282, Px), new(0.5, 0.5)));

        Assert.IsType<GrabOutcome.Applied>(outcome);
        Assert.Equal(2, editor.State.Regions.Count);
        Assert.All(editor.State.Regions, r => Assert.Equal(RegionFlow, r.Flow));
        var sides = editor.State.Regions.Select(BoundsPx).OrderBy(b => b.Left).ToArray();
        Assert.True(sides[0].Right <= 230, $"Left piece reaches {sides[0].Right}.");
        Assert.True(sides[1].Left >= 282, $"Right piece starts at {sides[1].Left}.");
    }

    [Fact]
    public void RemovingAllOfARegion_DeletesIt()
    {
        var editor = Editor(RegionEditMode.Free, Square(0.3, 0.3, 0.6, 0.6));
        Select(editor, new(0.45, 0.45));

        editor.ApplyGrab(Remove(Box(100, 100, 400, 400), new(0.45, 0.45)));

        Assert.Empty(editor.State.Regions);
        Assert.Null(editor.SelectedRegion);
    }

    [Fact]
    public void RemoveWithNothingSelected_AffectsEveryOverlappedRegion()
    {
        var editor = Editor(RegionEditMode.Free, Square(0.1, 0.2, 0.4, 0.8), Square(0.6, 0.2, 0.9, 0.8));

        editor.ApplyGrab(Remove(Box(0, 358, Px, Px), new(0.5, 0.9)));

        Assert.Equal(2, editor.State.Regions.Count);
        Assert.All(editor.State.Regions, r => Assert.True(BoundsPx(r).Bottom <= 358, $"Region still reaches {BoundsPx(r).Bottom}."));
    }

    [Fact]
    public void RemoveWithASelection_AffectsOnlyTheSelectedRegion()
    {
        var left = Square(0.1, 0.2, 0.4, 0.8);
        var editor = Editor(RegionEditMode.Free, left, Square(0.6, 0.2, 0.9, 0.8));
        Select(editor, new(0.75, 0.5));

        editor.ApplyGrab(Remove(Box(0, 358, Px, Px), new(0.5, 0.9)));

        Assert.Equal(left, editor.State.Regions[0]);
        Assert.True(BoundsPx(editor.State.Regions[1]).Bottom <= 358);
        Assert.Equal(1, editor.SelectedRegion);
    }

    // A small region top left, and two the bottom strip (y ≥ 358 px) cuts: B on the right, C on the left.
    private static (Region A, Region B, Region C) ThreeRegions() =>
        (Square(0.1, 0.1, 0.3, 0.3), Square(0.5, 0.2, 0.9, 0.8), Square(0.05, 0.45, 0.4, 0.85));

    [Fact]
    public void RemoveWithNothingSelected_StartedInsideARegion_StillTakesFromEveryOverlappedRegion()
    {
        var (a, b, c) = ThreeRegions();
        var editor = Editor(RegionEditMode.Free, a, b, c);

        editor.ApplyGrab(Remove(Box(0, 358, Px, Px), new(0.7, 0.75)));

        Assert.Equal(a, editor.State.Regions[0]);
        Assert.All(editor.State.Regions.Skip(1), r => Assert.True(BoundsPx(r).Bottom <= 358, $"Region still reaches {BoundsPx(r).Bottom}."));
    }

    [Fact]
    public void RemoveMissingTheSelection_TakesFromTheRegionItStartedInside()
    {
        var (a, b, c) = ThreeRegions();
        var editor = Editor(RegionEditMode.Free, a, b, c);
        Select(editor, new(0.2, 0.2));

        editor.ApplyGrab(Remove(Box(0, 358, Px, Px), new(0.7, 0.75)));

        Assert.Equal([a, c], [editor.State.Regions[0], editor.State.Regions[2]]);
        Assert.True(BoundsPx(editor.State.Regions[1]).Bottom <= 358, $"B still reaches {BoundsPx(editor.State.Regions[1]).Bottom}.");
    }

    [Fact]
    public void RemoveMissingTheSelection_StartedOutsideEveryRegion_TakesFromEveryOverlappedRegion()
    {
        var (a, b, c) = ThreeRegions();
        var editor = Editor(RegionEditMode.Free, a, b, c);
        Select(editor, new(0.2, 0.2));

        editor.ApplyGrab(Remove(Box(0, 358, Px, Px), new(0.45, 0.9)));

        Assert.Equal(a, editor.State.Regions[0]);
        Assert.All(editor.State.Regions.Skip(1), r => Assert.True(BoundsPx(r).Bottom <= 358, $"Region still reaches {BoundsPx(r).Bottom}."));
    }

    [Fact]
    public void RemoveOverlappingTheSelection_TakesOnlyFromItEvenWhenStartedInsideAnother()
    {
        var (a, b, c) = ThreeRegions();
        var editor = Editor(RegionEditMode.Free, a, b, c);
        Select(editor, new(0.2, 0.6));

        editor.ApplyGrab(Remove(Box(0, 358, Px, Px), new(0.7, 0.75)));

        Assert.Equal([a, b], [editor.State.Regions[0], editor.State.Regions[1]]);
        Assert.True(BoundsPx(editor.State.Regions[2]).Bottom <= 358);
        Assert.Equal(2, editor.SelectedRegion);
    }

    [Fact]
    public void RemoveMissingEveryRegion_IsUnchanged()
    {
        var editor = Editor(RegionEditMode.Free, Square(0.1, 0.1, 0.3, 0.3));

        var outcome = editor.ApplyGrab(Remove(Disc(400, 400, 30), new(0.78, 0.78)));

        Assert.IsType<GrabOutcome.Unchanged>(outcome);
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void GrabNeedingASeventeenthRegion_KeepsSixteenAndReportsIt()
    {
        var squares = Enumerable.Range(0, 15).Select(i => Square(0.02 + (i * 0.064), 0.02, 0.06 + (i * 0.064), 0.06)).ToArray();
        var editor = Editor(RegionEditMode.Free, squares);
        var grab = Union(Disc(100, 400, 30), Disc(250, 400, 20), Disc(400, 400, 15));

        var outcome = editor.ApplyGrab(Add(grab, AtPx(100, 400)));

        Assert.Equal(new GrabOutcome.Applied(WasFullySimplified: false, HitRegionLimit: true), outcome);
        Assert.Equal(RegionSet.MaxRegions, editor.State.Regions.Count);
        var added = BoundsPx(editor.State.Regions[15]);
        Assert.InRange((added.Left + added.Right) / 2, 98, 102);
        Assert.InRange(added.Right - added.Left, 58, 62);
        Assert.Equal(15, editor.SelectedRegion);
    }

    [Fact]
    public void GrabAtTheRegionLimitTouchingNothing_ReportsTheLimitAndChangesNothing()
    {
        var squares = Enumerable.Range(0, 16).Select(i => Square(0.02 + (i * 0.06), 0.02, 0.05 + (i * 0.06), 0.06)).ToArray();
        var editor = Editor(RegionEditMode.Free, squares);
        editor.SetFeather(2, commit: true);
        var before = editor.State;

        var outcome = editor.ApplyGrab(Add(Disc(256, 400, 30), AtPx(256, 400)));

        Assert.IsType<GrabOutcome.RegionLimitReached>(outcome);
        Assert.Equal(before, editor.State);
        // Only the soft-edge step is there to undo: the grab added none.
        editor.Undo();
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void SpeckGrab_ChangesNothingAndAddsNoUndoStep()
    {
        var initial = new RegionSet([Square(0.2, 0.2, 0.4, 0.4)]);
        var editor = new RegionEditor(initial);

        // Right next to the region: a speck must not join it either.
        var outcome = editor.ApplyGrab(Add(Box(210, 150, 211, 151), AtPx(210, 150)));

        Assert.IsType<GrabOutcome.Unchanged>(outcome);
        Assert.False(editor.CanUndo);
        Assert.Equal(initial, editor.State);
    }

    [Fact]
    public void OneGrab_IsOneUndoStep_AndUndoRestoresExactly()
    {
        var initial = new RegionSet([new Region(HandEdited) { Flow = RegionFlow }], FeatherPct: 2);
        var editor = new RegionEditor(initial, RegionEditMode.Flow);

        editor.ApplyGrab(Add(Disc(0.73 * Px, 0.5 * Px, 45), new(0.9, 0.5)));

        Assert.NotEqual(initial, editor.State);
        editor.Undo();
        Assert.Equal(initial, editor.State);
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void ApplyGrab_RaisesChanged()
    {
        var editor = Editor(RegionEditMode.Free);
        var raised = 0;
        editor.Changed += (_, _) => raised++;

        editor.ApplyGrab(Add(Disc(256, 256, 40), new(0.5, 0.5)));

        Assert.Equal(1, raised);
    }

    [Fact]
    public void WindGrowth_ExtendsTheOutlineBeyondTheGrab()
    {
        var growPx = (int)Math.Round(0.01 * Px);
        var grown = Editor(RegionEditMode.Flow);
        var plain = Editor(RegionEditMode.Flow);

        grown.ApplyGrab(Add(Box(200, 200, 300, 300), new(0.5, 0.5), growPx: growPx));
        plain.ApplyGrab(Add(Box(200, 200, 300, 300), new(0.5, 0.5)));

        var g = BoundsPx(Assert.Single(grown.State.Regions));
        Assert.True(g.Left <= 196 && g.Top <= 196 && g.Right >= 304 && g.Bottom >= 304, $"Grown bounds {g}.");
        var p = BoundsPx(Assert.Single(plain.State.Regions));
        Assert.True(p.Left >= 199 && p.Top >= 199 && p.Right <= 301 && p.Bottom <= 301, $"Plain bounds {p}.");
    }

    [Fact]
    public void WindGrowth_StopsAtTheDesktopVisiblePart()
    {
        // The desktop shows x 0.35-0.65 (pixels 179-333 of 512); the grab fills that band's middle rows.
        var limit = PixelRect.From(new NormalizedRect(0.35, 0, 0.65, 1), Px, Px);
        var editor = Editor(RegionEditMode.Flow);

        editor.ApplyGrab(Add(Box(limit.Left, 150, limit.Right, 350), new(0.5, 0.5), growPx: 10, limit: limit));

        var region = Assert.Single(editor.State.Regions);
        Assert.All(region.Points, p => Assert.InRange(p.X, (double)limit.Left / Px, (double)limit.Right / Px));
        // The growth still applies inside it.
        Assert.True(BoundsPx(region).Top <= 141, $"Grown top {BoundsPx(region).Top}.");
    }

    [Fact]
    public void RemovingGrab_IsNeverGrown()
    {
        var editor = Editor(RegionEditMode.Flow, Square(0.2, 0.2, 0.8, 0.8));

        editor.ApplyGrab(new WandGrabRequest(Box(0, 300, Px, Px), new(0.5, 0.9), IsRemove: true, IsNewRegion: false, GrowPx: 5, WholeImage));

        Assert.InRange(BoundsPx(Assert.Single(editor.State.Regions)).Bottom, 299, 300);
    }

    [Fact]
    public void PlaneMode_IgnoresGrabs()
    {
        var initial = new RegionSet([Square(0.2, 0.2, 0.4, 0.4)]);
        var editor = new RegionEditor(initial, RegionEditMode.Plane);

        var outcome = editor.ApplyGrab(Add(Disc(0.45 * Px, 0.3 * Px, 30), new(0.5, 0.3)));

        Assert.IsType<GrabOutcome.Unchanged>(outcome);
        Assert.Equal(initial, editor.State);
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void Disabled_IgnoresGrabs()
    {
        var editor = Editor(RegionEditMode.Free);
        editor.SetEnabled(false);

        var outcome = editor.ApplyGrab(Add(Disc(256, 256, 40), new(0.5, 0.5)));

        Assert.IsType<GrabOutcome.Unchanged>(outcome);
        Assert.Empty(editor.State.Regions);
    }

    [Fact]
    public void ApplyGrab_WorksWithoutAView()
    {
        var editor = new RegionEditor(RegionSet.Empty);

        var outcome = editor.ApplyGrab(Add(Disc(256, 256, 40), new(0.5, 0.5)));

        Assert.IsType<GrabOutcome.Applied>(outcome);
        Assert.Single(editor.State.Regions);
    }

    [Fact]
    public void AddingOnOneSide_KeepsAFarNotchExactly()
    {
        // A sharp notch cut into the left side; its tip is a reflex corner that gap closing would round off.
        RegionPoint[] notched = [new(0.30, 0.20), new(0.70, 0.20), new(0.70, 0.80), new(0.30, 0.80), new(0.30, 0.53), new(0.40, 0.50), new(0.30, 0.47)];
        var editor = Editor(RegionEditMode.Free, new Region(notched));

        editor.ApplyGrab(Add(Disc(0.72 * Px, 0.5 * Px, 30), new(0.8, 0.5)));

        var result = Assert.Single(editor.State.Regions).Points;
        AssertKeptInCyclicOrder(result, notched);
        Assert.True(BoundsPx(editor.State.Regions[0]).Right > (0.72 * Px) + 25);
    }

    [Theory]
    [InlineData(4, 160)]
    [InlineData(4, 135)]
    [InlineData(4, 200)]
    [InlineData(8, 160)]
    [InlineData(8, 135)]
    [InlineData(8, 200)]
    [InlineData(15, 160)]
    [InlineData(15, 135)]
    [InlineData(15, 200)]
    [InlineData(15, 180)]
    public void AddingFarFromANarrowSpike_KeepsEveryCornerExactly(double widthDeg, double directionDeg)
    {
        // A full-size work image (closing radius 6). A square with a hand-drawn spike 150 px long out of its left
        // side, so thin that its tip rasterizes to stray pixels; the grab is on the square's right side, ~550 px away.
        const int width = 2048;
        const int height = 1365;
        var half = Math.Tan(widthDeg / 2 * Math.PI / 180) * 150;
        var direction = directionDeg * Math.PI / 180;
        var (baseX, baseY) = (0.4 * width, 0.5 * height);
        var (nx, ny) = (-Math.Sin(direction), Math.Cos(direction));
        var tip = new RegionPoint((baseX + (150 * Math.Cos(direction))) / width, (baseY + (150 * Math.Sin(direction))) / height);
        var side1 = new RegionPoint((baseX + (half * nx)) / width, (baseY + (half * ny)) / height);
        var side2 = new RegionPoint((baseX - (half * nx)) / width, (baseY - (half * ny)) / height);
        var (lower, upper) = side1.Y > side2.Y ? (side1, side2) : (side2, side1);
        RegionPoint[] spiked = [new(0.4, 0.3), new(0.6, 0.3), new(0.6, 0.7), new(0.4, 0.7), lower, tip, upper];
        Assert.True(OutlineTracer.IsSimple(spiked));
        var editor = new RegionEditor(new RegionSet([new Region(spiked)]));
        var grab = new PixelMask(width, height);
        for (var y = (int)(0.45 * height); y < (int)(0.55 * height); y++)
        {
            for (var x = (int)(0.6 * width) - 5; x < (int)(0.65 * width); x++)
            {
                grab[x, y] = true;
            }
        }

        var outcome = editor.ApplyGrab(new WandGrabRequest(grab, new(0.62, 0.5), IsRemove: false, IsNewRegion: false, GrowPx: 0, new PixelRect(0, 0, width, height)));

        Assert.Equal(new GrabOutcome.Applied(WasFullySimplified: false, HitRegionLimit: false), outcome);
        var region = Assert.Single(editor.State.Regions);
        AssertKeptInCyclicOrder(region.Points, spiked);
        Assert.True(region.Points.Max(p => p.X) > 0.64, "The grab was not added.");
    }

    private static (Region Region, double SpikeTipX) SpikedSquare()
    {
        // A full-size work image (min piece 1,398 px). A square with a rectangular spike, 10 px high and 130 px long,
        // out of its left side at y = 682.
        const int width = 2048;
        const int height = 1365;
        RegionPoint[] spiked =
        [
            new(0.4, 0.3), new(0.6, 0.3), new(0.6, 0.7), new(0.4, 0.7),
            new(0.4, 687.0 / height), new((0.4 * width - 130) / width, 687.0 / height),
            new((0.4 * width - 130) / width, 677.0 / height), new(0.4, 677.0 / height),
        ];
        Assert.True(OutlineTracer.IsSimple(spiked));
        return (new Region(spiked), spiked[5].X);
    }

    private static PixelMask FullSizeBox(int left, int top, int right, int bottom)
    {
        var mask = new PixelMask(2048, 1365);
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                mask[x, y] = true;
            }
        }
        return mask;
    }

    [Fact]
    public void RemovingAStripAcrossASpike_DropsTheTipFragmentBelowTheMinimumPieceSize()
    {
        var (region, tipX) = SpikedSquare();
        var editor = new RegionEditor(new RegionSet([region]));
        var grab = FullSizeBox(759, 632, 779, 732);
        var fullImage = new PixelRect(0, 0, 2048, 1365);

        var outcome = editor.ApplyGrab(new WandGrabRequest(grab, new(769.0 / 2048, 682.0 / 1365), IsRemove: true, IsNewRegion: false, GrowPx: 0, fullImage));

        Assert.IsType<GrabOutcome.Applied>(outcome);
        var result = Assert.Single(editor.State.Regions);
        Assert.True(result.Points.Min(p => p.X) > tipX + (50.0 / 2048), "The cut-off tip came back.");
    }

    [Fact]
    public void RemovingAStripAcrossASpikeAndABiteOfTheBody_TakesBoth()
    {
        var (region, tipX) = SpikedSquare();
        var editor = new RegionEditor(new RegionSet([region]));
        var biteTop = 400;
        var grab = FullSizeBox(759, 632, 779, 732);
        grab.UnionWith(FullSizeBox(900, biteTop, 1000, 460));
        var fullImage = new PixelRect(0, 0, 2048, 1365);

        var outcome = editor.ApplyGrab(new WandGrabRequest(grab, new(769.0 / 2048, 682.0 / 1365), IsRemove: true, IsNewRegion: false, GrowPx: 0, fullImage));

        Assert.IsType<GrabOutcome.Applied>(outcome);
        var result = Assert.Single(editor.State.Regions);
        Assert.True(result.Points.Min(p => p.X) > tipX + (50.0 / 2048), "The cut-off tip came back.");
        Assert.True(Area(result) < Area(region) - (100.0 * 50 / (2048 * 1365)), "The bite was not removed.");
    }

    [Fact]
    public void AddingToOneEndOfAHairlineNeck_KeepsTheFarEndInTheSameRegion()
    {
        // Two squares joined by a neck so thin it rasterizes to no pixels: the region's pixels are two pieces, and
        // the larger one is far from the grab.
        RegionPoint[] dumbbell =
        [
            new(0.05, 0.3), new(0.35, 0.3), new(0.35, 0.4997), new(0.6, 0.4997), new(0.6, 0.4), new(0.8, 0.4),
            new(0.8, 0.6), new(0.6, 0.6), new(0.6, 0.5003), new(0.35, 0.5003), new(0.35, 0.7), new(0.05, 0.7),
        ];
        var editor = Editor(RegionEditMode.Flow, new Region(dumbbell) { Flow = RegionFlow });

        var outcome = editor.ApplyGrab(Add(Disc(0.82 * Px, 0.5 * Px, 20), new(0.82, 0.5)));

        Assert.IsType<GrabOutcome.Applied>(outcome);
        var region = Assert.Single(editor.State.Regions);
        Assert.Equal(RegionFlow, region.Flow);
        AssertKeptInCyclicOrder(region.Points, dumbbell.Where(p => p.X < 0.7).ToArray());
        Assert.True(BoundsPx(region).Right > (0.82 * Px) + 15, "The grab was not added.");
    }

    [Fact]
    public void AddingABump_KeepsTheHandCornersOnTheFarSide()
    {
        var editor = Editor(RegionEditMode.Free, new Region(HandEdited));

        var outcome = editor.ApplyGrab(Add(Disc(0.73 * Px, 0.5 * Px, 45), new(0.9, 0.5)));

        Assert.Equal(new GrabOutcome.Applied(WasFullySimplified: false, HitRegionLimit: false), outcome);
        AssertKeptInCyclicOrder(editor.State.Regions[0].Points, HandEdited.Where(p => p.X < 0.6).ToArray());
    }

    [Fact]
    public void AddingThroughAOnePixelDiagonalNeck_KeepsTheFarCorners()
    {
        var editor = Editor(RegionEditMode.Free, new Region(HandEdited));
        var neck = new PixelMask(Px, Px);
        for (var k = 0; k <= 80; k++)
        {
            neck[445 - k, 256 - k] = true;
        }

        var outcome = editor.ApplyGrab(Add(Union(Disc(460.8, 256, 20), neck), AtPx(460, 256)));

        Assert.IsType<GrabOutcome.Applied>(outcome);
        var region = Assert.Single(editor.State.Regions);
        Assert.True(BoundsPx(region).Right > 470, $"The blob was not joined: right edge {BoundsPx(region).Right}.");
        AssertKeptInCyclicOrder(region.Points, HandEdited.Where(p => p.X < 0.6).ToArray());
    }

    [Fact]
    public void NewRegionWithADiagonalTwig_KeepsTheDiscsShape()
    {
        var editor = Editor(RegionEditMode.Free);
        var twig = new PixelMask(Px, Px);
        for (var k = 0; k <= 30; k++)
        {
            twig[298 + k, 298 + k] = true;
        }
        var grab = Union(Disc(256, 256, 60), twig);
        // The joined piece: every pixel of the grab plus about one per diagonal step of the twig outside the disc.
        var joinedPixels = grab.Count + 30;

        editor.ApplyGrab(Add(grab, new(0.5, 0.5)));

        var region = Assert.Single(editor.State.Regions);
        Assert.True(region.Points.Count >= 20, $"Only {region.Points.Count} corners.");
        Assert.InRange(Area(region) * Px * Px, joinedPixels * 0.95, joinedPixels * 1.05);
    }

    [Fact]
    public void EveryProducedRegion_IsValid()
    {
        var editor = Editor(RegionEditMode.Flow);

        editor.ApplyGrab(Add(Disc(150, 150, 50), AtPx(150, 150)));
        editor.ApplyGrab(Add(Union(Disc(380, 380, 60), Disc(420, 300, 25)), AtPx(380, 380)));
        editor.ApplyGrab(Add(Disc(205, 150, 30), AtPx(205, 150)));
        editor.ClearSelection();
        editor.ApplyGrab(Remove(Box(0, 370, Px, 384), AtPx(380, 377)));
        editor.ApplyGrab(Add(Disc(150, 150, 20), AtPx(150, 150), isNewRegion: true));
        editor.ApplyGrab(Remove(Disc(130, 130, 25), AtPx(130, 130)));
        editor.ApplyGrab(Add(Disc(0, 0, 40), AtPx(1, 1), growPx: 5));

        Assert.True(editor.State.Regions.Count >= 4, $"Only {editor.State.Regions.Count} regions.");
        Assert.True(editor.State.IsValid);
        Assert.All(editor.State.Regions, r => Assert.True(OutlineTracer.IsSimple(r.Points)));
    }

    [Fact]
    public void IsOverHandle_TrueOnACornerOfTheSelectedRegionOnly()
    {
        var editor = Editor(RegionEditMode.Free, Square(0.35, 0.35, 0.65, 0.65), Square(0.7, 0.7, 0.9, 0.9));
        Select(editor, new(0.5, 0.5));

        Assert.True(editor.IsOverHandle(new(352, 349)));
        Assert.False(editor.IsOverHandle(new(500, 500)));
        Assert.False(editor.IsOverHandle(new(700, 700)));

        editor.ClearSelection();

        Assert.False(editor.IsOverHandle(new(352, 349)));
    }

    [Fact]
    public void IsOverHandle_TrueOnTheSelectedRegionsArrowHandle()
    {
        var editor = Editor(RegionEditMode.Flow, Square(0.35, 0.35, 0.65, 0.65, RegionFlow));
        Select(editor, new(0.5, 0.5));

        // Centroid (0.5, 0.5) plus the flow puts the head at (550, 600).
        Assert.True(editor.IsOverHandle(new(550, 600)));
    }

    [Fact]
    public void ClearSelection_DropsTheSelectionAndCancelsADrag()
    {
        var initial = new RegionSet([Square(0.35, 0.35, 0.65, 0.65)]);
        var editor = new RegionEditor(initial);
        editor.SetView(FullView);
        Select(editor, new(0.5, 0.5));
        editor.PointerDown(new(350, 350));
        editor.PointerMove(new(300, 300));
        var raised = 0;
        editor.Changed += (_, _) => raised++;

        editor.ClearSelection();

        Assert.Null(editor.SelectedRegion);
        Assert.Equal(initial, editor.State);
        Assert.Equal(1, raised);
        editor.PointerUp();
        Assert.False(editor.CanUndo);
    }
}
