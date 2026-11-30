using System.Drawing;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Regions.Wand;

namespace LiveWallpaper.Core.Tests.Regions.Wand;

public sealed class WandToolTests
{
    // A 100 × 100 px view of the whole image: one screen pixel per work pixel on a 100 × 100 image.
    private static readonly RegionView FullView = new(new RectangleF(0, 0, 100, 100), new Size(100, 100), 1);

    private static WandImage Image(int width, int height, Func<int, int, byte> greyAt)
    {
        var bgra = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;
                var grey = greyAt(x, y);
                bgra[i] = grey;
                bgra[i + 1] = grey;
                bgra[i + 2] = grey;
                bgra[i + 3] = 255;
            }
        }
        return new WandImage(width, height, bgra);
    }

    private static WandImage Plain(int width = 100, int height = 100) => Image(width, height, static (_, _) => 128);

    // Vertical stripes 10 px wide, alternating far-apart greys: a click grabs one stripe.
    private static WandImage Stripes() => Image(100, 100, static (x, _) => (x / 10) % 2 == 0 ? (byte)0 : (byte)255);

    private static WandTool OnTool(WandImage image)
    {
        var tool = new WandTool();
        tool.SetImage(image);
        tool.Toggle();
        return tool;
    }

    private static void Click(WandTool tool, RegionPoint screen, bool isRemove = false, bool isNewRegion = false) =>
        tool.BeginStroke(FullView, NormalizedRect.Unit, screen, isRemove, isNewRegion);

    private static IEnumerable<(int X, int Y)> SetPixels(PixelMask mask)
    {
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                if (mask[x, y])
                {
                    yield return (x, y);
                }
            }
        }
    }

    [Fact]
    public void Toggle_DoesNothingUntilTheImageIsReady()
    {
        var tool = new WandTool();

        tool.Toggle();
        Assert.False(tool.IsAvailable);
        Assert.False(tool.IsOn);

        tool.SetImage(Plain());
        Assert.True(tool.IsAvailable);
        tool.Toggle();
        Assert.True(tool.IsOn);
        tool.Toggle();
        Assert.False(tool.IsOn);
    }

    [Fact]
    public void SettingNoImage_TurnsTheWandOffAndMakesItUnavailable()
    {
        var tool = OnTool(Plain());

        tool.SetImage(null);

        Assert.False(tool.IsOn);
        Assert.False(tool.IsAvailable);
    }

    [Fact]
    public void PlaneMode_TurnsTheWandOffAndMakesItUnavailable()
    {
        var tool = OnTool(Plain());

        tool.SetMode(RegionEditMode.Plane);
        Assert.False(tool.IsOn);
        Assert.False(tool.IsAvailable);
        tool.Toggle();
        Assert.False(tool.IsOn);

        tool.SetMode(RegionEditMode.Flow);
        Assert.True(tool.IsAvailable);
        Assert.False(tool.IsOn);
    }

    [Fact]
    public void Escape_ClearsTheSelectionFirstThenTurnsOff()
    {
        var editor = new RegionEditor(new RegionSet([new Region([new(0.2, 0.2), new(0.8, 0.2), new(0.8, 0.8), new(0.2, 0.8)])]));
        editor.SetView(FullView);
        editor.PointerDown(new RegionPoint(50, 50));
        editor.PointerUp();
        Assert.Equal(0, editor.SelectedRegion);
        var tool = OnTool(Plain());

        Assert.True(tool.Escape(editor));
        Assert.Null(editor.SelectedRegion);
        Assert.True(tool.IsOn);

        Assert.True(tool.Escape(editor));
        Assert.False(tool.IsOn);

        Assert.False(tool.Escape(editor));
    }

    [Fact]
    public void SettingANewImage_CancelsTheStrokeInProgress()
    {
        var tool = OnTool(Plain());
        Click(tool, new RegionPoint(50, 50));
        Assert.NotNull(tool.LiveGrab);

        tool.SetImage(Plain());

        Assert.Null(tool.LiveGrab);
        Assert.Null(tool.EndStroke(isWindTab: false));
        Assert.True(tool.IsOn);
    }

    [Fact]
    public void TurnOffMidStroke_ClearsTheLiveGrab()
    {
        var tool = OnTool(Plain());
        Click(tool, new RegionPoint(50, 50), isRemove: true);
        Assert.True(tool.IsRemoving);

        tool.TurnOff();

        Assert.False(tool.IsOn);
        Assert.Null(tool.LiveGrab);
        Assert.False(tool.IsRemoving);
        Assert.Null(tool.EndStroke(isWindTab: false));
    }

    [Fact]
    public void CancelStroke_DropsTheStrokeButKeepsTheWandOn()
    {
        var tool = OnTool(Plain());
        Click(tool, new RegionPoint(50, 50));

        tool.CancelStroke();

        Assert.Null(tool.LiveGrab);
        Assert.True(tool.IsOn);
        Assert.Null(tool.EndStroke(isWindTab: false));
    }

    [Fact]
    public void BeginStroke_DoesNothingWhileTheWandIsOff()
    {
        var tool = new WandTool();
        tool.SetImage(Plain());

        Click(tool, new RegionPoint(50, 50));

        Assert.Null(tool.LiveGrab);
        Assert.Null(tool.EndStroke(isWindTab: false));
    }

    [Fact]
    public void EndStroke_OnWindAddsTheOnePercentMargin()
    {
        var tool = OnTool(Plain(width: 20, height: 1000));
        var view = new RegionView(new RectangleF(0, 0, 20, 1000), new Size(20, 1000), 1);

        tool.BeginStroke(view, NormalizedRect.Unit, new RegionPoint(10, 500), isRemove: false, isNewRegion: false);
        Assert.Equal(10, tool.EndStroke(isWindTab: true)?.GrowPx);

        tool.BeginStroke(view, NormalizedRect.Unit, new RegionPoint(10, 500), isRemove: true, isNewRegion: false);
        Assert.Equal(0, tool.EndStroke(isWindTab: true)?.GrowPx);

        tool.BeginStroke(view, NormalizedRect.Unit, new RegionPoint(10, 500), isRemove: false, isNewRegion: false);
        Assert.Equal(0, tool.EndStroke(isWindTab: false)?.GrowPx);
    }

    [Fact]
    public void EndStroke_ReturnsTheGrabWhereTheStrokeStartedAndClearsIt()
    {
        var tool = OnTool(Stripes());
        Click(tool, new RegionPoint(25, 40), isRemove: true, isNewRegion: true);

        var request = tool.EndStroke(isWindTab: false);

        Assert.NotNull(request);
        Assert.Equal(new RegionPoint(0.25, 0.4), request.StartImage);
        Assert.True(request.IsRemove);
        Assert.True(request.IsNewRegion);
        // The stripe x 20-29, every row.
        Assert.Equal(1000, request.Grab.Count);
        Assert.All(SetPixels(request.Grab), p => Assert.InRange(p.X, 20, 29));
        Assert.Null(tool.LiveGrab);
        Assert.Null(tool.EndStroke(isWindTab: false));
    }

    [Fact]
    public void Stroke_IsLimitedToTheDesktopVisiblePart()
    {
        var tool = OnTool(Plain());

        tool.BeginStroke(FullView, new NormalizedRect(0.25, 0, 0.75, 1), new RegionPoint(50, 50), isRemove: false, isNewRegion: false);

        var grab = tool.LiveGrab;
        Assert.NotNull(grab);
        Assert.Equal(50 * 100, grab.Count);
        Assert.All(SetPixels(grab), p => Assert.InRange(p.X, 25, 74));
    }

    [Fact]
    public void ExtendStroke_SamplesAlongThePointerPath()
    {
        var tool = OnTool(Stripes());
        Click(tool, new RegionPoint(5, 50));

        // 4 px spacing hits every 10 px stripe on the way from x 5 to x 45.
        tool.ExtendStroke(new RegionPoint(45, 50));

        var grab = tool.LiveGrab;
        Assert.NotNull(grab);
        Assert.Equal(50 * 100, grab.Count);
        Assert.All(SetPixels(grab), p => Assert.InRange(p.X, 0, 49));
    }

    [Fact]
    public void Stroke_MapsScreenToImageThroughTheView()
    {
        var tool = OnTool(Stripes());
        // The image drawn at 2× from (100, 0): screen x 150 is image x 25, in the stripe x 20-29.
        var zoomed = new RegionView(new RectangleF(100, 0, 200, 200), new Size(400, 200), 1);

        tool.BeginStroke(zoomed, NormalizedRect.Unit, new RegionPoint(150, 80), isRemove: false, isNewRegion: false);

        var request = tool.EndStroke(isWindTab: false);
        Assert.NotNull(request);
        Assert.Equal(new RegionPoint(0.25, 0.4), request.StartImage);
        Assert.All(SetPixels(request.Grab), p => Assert.InRange(p.X, 20, 29));
        Assert.Equal(1000, request.Grab.Count);
    }

    [Fact]
    public void Stroke_PressPastTheImageEdge_DoesNothing()
    {
        var tool = OnTool(Stripes());
        // The image ends at screen x 100; x 130 is on the bar beside it.
        var view = new RegionView(new RectangleF(0, 0, 100, 100), new Size(200, 100), 1);

        tool.BeginStroke(view, NormalizedRect.Unit, new RegionPoint(130, 50), isRemove: false, isNewRegion: false);

        Assert.Null(tool.LiveGrab);
        Assert.Null(tool.EndStroke(isWindTab: false));
    }

    [Fact]
    public void Stroke_PressOnThePartTheDesktopDoesNotShow_DoesNothing()
    {
        var tool = OnTool(Plain());

        tool.BeginStroke(FullView, new NormalizedRect(0.25, 0, 0.75, 1), new RegionPoint(90, 50), isRemove: false, isNewRegion: false);

        Assert.Null(tool.LiveGrab);
        Assert.Null(tool.EndStroke(isWindTab: false));
    }

    [Fact]
    public void Stroke_DraggedPastTheImageEdge_ClampsOntoTheEdgePixel()
    {
        var tool = OnTool(Stripes());
        var view = new RegionView(new RectangleF(0, 0, 100, 100), new Size(200, 100), 1);
        tool.BeginStroke(view, NormalizedRect.Unit, new RegionPoint(95, 50), isRemove: false, isNewRegion: false);
        Assert.NotNull(tool.LiveGrab);

        // From the stripe x 90-99 out onto the bar: the samples past the edge clamp to work pixel 99, so the stroke
        // goes on (here, re-sampling the stripe it already has) instead of ending.
        tool.ExtendStroke(new RegionPoint(130, 20));

        var grab = tool.LiveGrab;
        Assert.NotNull(grab);
        Assert.Equal(1000, grab.Count);
        Assert.All(SetPixels(grab), p => Assert.InRange(p.X, 90, 99));
        Assert.NotNull(tool.EndStroke(isWindTab: false));
    }

    [Fact]
    public void EndStroke_CarriesTheDesktopVisiblePartAsTheLimit()
    {
        var tool = OnTool(Plain());

        tool.BeginStroke(FullView, new NormalizedRect(0.25, 0.1, 0.75, 1), new RegionPoint(50, 50), isRemove: false, isNewRegion: false);

        Assert.Equal(new PixelRect(25, 10, 75, 100), tool.EndStroke(isWindTab: true)?.Limit);
    }

    [Fact]
    public void TolerancePct_DefaultsTo30AndClampsTo0Through100()
    {
        var tool = new WandTool();
        Assert.Equal(30, tool.TolerancePct);

        tool.TolerancePct = 150;
        Assert.Equal(100, tool.TolerancePct);
        tool.TolerancePct = -5;
        Assert.Equal(0, tool.TolerancePct);
        tool.TolerancePct = double.NaN;
        Assert.Equal(0, tool.TolerancePct);
    }

    [Fact]
    public void TolerancePct_SetsTheStrokesThreshold()
    {
        // Left half grey 100, right half grey 140: 40 apart, just over the default threshold of 38.
        var image = Image(100, 100, static (x, _) => x < 50 ? (byte)100 : (byte)140);
        var tool = OnTool(image);

        Click(tool, new RegionPoint(10, 50));
        Assert.Equal(5000, tool.EndStroke(isWindTab: false)?.Grab.Count);

        tool.TolerancePct = 32; // threshold 41
        Click(tool, new RegionPoint(10, 50));
        Assert.Equal(10000, tool.EndStroke(isWindTab: false)?.Grab.Count);
    }

    [Fact]
    public void Changed_FiresOnEachStateChange()
    {
        var tool = new WandTool();
        var count = 0;
        tool.Changed += (_, _) => count++;

        tool.SetImage(Plain());
        Assert.Equal(1, count);
        tool.Toggle();
        Assert.Equal(2, count);
        Click(tool, new RegionPoint(10, 10), isRemove: true);
        Assert.Equal(3, count);
        tool.EndStroke(isWindTab: false);
        Assert.Equal(4, count);
        tool.TolerancePct = 50;
        Assert.Equal(5, count);
        tool.TolerancePct = 50;
        Assert.Equal(5, count);
        tool.CancelStroke();
        Assert.Equal(5, count);
        tool.SetMode(RegionEditMode.Plane);
        Assert.Equal(6, count);
    }

    [Fact]
    public void Changed_FiresWhenExtendingGrowsTheGrab()
    {
        var tool = OnTool(Stripes());
        Click(tool, new RegionPoint(5, 50));
        var count = 0;
        tool.Changed += (_, _) => count++;

        tool.ExtendStroke(new RegionPoint(15, 50));
        Assert.Equal(1, count);
        // Still inside the stripes already grabbed: nothing new.
        tool.ExtendStroke(new RegionPoint(6, 52));
        Assert.Equal(1, count);
    }
}
