using System.Drawing;
using LiveWallpaper.Core.Desktop;

namespace LiveWallpaper.Core.Tests;

public sealed class ScreenCoverageTests
{
    // A 1920×1080 screen to the right of the main one, with a 48 px taskbar at the bottom.
    private static readonly Rectangle Monitor = new(1920, 0, 1920, 1080);
    private static readonly Rectangle WorkArea = new(1920, 0, 1920, 1032);

    private static TopLevelWindow Window(Rectangle bounds) => new(bounds, IsVisible: true, IsMinimized: false, IsCloaked: false,
        IsClickThrough: false, IsToolWindow: false, IsShell: false);

    [Fact]
    public void AMaximizedWindow_CoversTheScreen()
    {
        // Windows places a maximized window's invisible resize border just past the work area.
        var maximized = Rectangle.Inflate(WorkArea, 8, 8);

        Assert.True(ScreenCoverage.IsCovered(WorkArea, [Window(maximized)]));
    }

    [Fact]
    public void AFullScreenWindow_CoversTheScreen()
    {
        Assert.True(ScreenCoverage.IsCovered(WorkArea, [Window(Monitor)]));
    }

    [Fact]
    public void ASmallerWindow_DoesNotCoverTheScreen()
    {
        Assert.False(ScreenCoverage.IsCovered(WorkArea, [Window(new Rectangle(2000, 100, 1200, 800))]));
    }

    [Fact]
    public void TwoSnappedHalves_DoNotCoverTheScreen()
    {
        var left = new Rectangle(1920, 0, 960, 1032);
        var right = new Rectangle(2880, 0, 960, 1032);

        Assert.False(ScreenCoverage.IsCovered(WorkArea, [Window(left), Window(right)]));
    }

    [Fact]
    public void AWindowMaximizedOnAnotherScreen_DoesNotCoverThisOne()
    {
        var mainScreen = Rectangle.Inflate(new Rectangle(0, 0, 1920, 1032), 8, 8);

        Assert.False(ScreenCoverage.IsCovered(WorkArea, [Window(mainScreen)]));
    }

    [Fact]
    public void OneCoveringWindowAmongOthers_CoversTheScreen()
    {
        Assert.True(ScreenCoverage.IsCovered(WorkArea, [Window(new Rectangle(0, 0, 800, 600)), Window(Monitor)]));
    }

    [Fact]
    public void AMinimizedWindow_DoesNotCover()
    {
        Assert.False(ScreenCoverage.IsCovered(WorkArea, [Window(Monitor) with { IsMinimized = true }]));
    }

    [Fact]
    public void AHiddenWindow_DoesNotCover()
    {
        Assert.False(ScreenCoverage.IsCovered(WorkArea, [Window(Monitor) with { IsVisible = false }]));
    }

    [Fact]
    public void ACloakedWindow_DoesNotCover()
    {
        // Windows on another virtual desktop, and suspended Store apps, are cloaked: visible to the API, not on screen.
        Assert.False(ScreenCoverage.IsCovered(WorkArea, [Window(Monitor) with { IsCloaked = true }]));
    }

    [Fact]
    public void AClickThroughOverlay_DoesNotCover()
    {
        Assert.False(ScreenCoverage.IsCovered(WorkArea, [Window(Monitor) with { IsClickThrough = true }]));
    }

    [Fact]
    public void AToolWindow_DoesNotCover()
    {
        Assert.False(ScreenCoverage.IsCovered(WorkArea, [Window(Monitor) with { IsToolWindow = true }]));
    }

    [Fact]
    public void TheDesktopItself_DoesNotCover()
    {
        // Progman and WorkerW span every screen; they are what the wallpaper draws into.
        Assert.False(ScreenCoverage.IsCovered(WorkArea, [Window(new Rectangle(0, 0, 3840, 1080)) with { IsShell = true }]));
    }

    [Fact]
    public void AWindowBehindTheDesktop_DoesNotCover()
    {
        // Show desktop (Win+D) brings the desktop in front of the open windows without minimizing them.
        var desktop = Window(new Rectangle(0, 0, 3840, 1080)) with { IsShell = true };

        Assert.False(ScreenCoverage.IsCovered(WorkArea, [desktop, Window(Monitor)]));
    }

    [Fact]
    public void AWindowInFrontOfTheDesktop_Covers()
    {
        var desktop = Window(new Rectangle(0, 0, 3840, 1080)) with { IsShell = true };

        Assert.True(ScreenCoverage.IsCovered(WorkArea, [Window(Monitor), desktop]));
    }

    [Fact]
    public void AnEmptyWorkArea_IsNeverCovered()
    {
        Assert.False(ScreenCoverage.IsCovered(Rectangle.Empty, [Window(Monitor)]));
    }

    [Fact]
    public void NoWindows_NothingIsCovered()
    {
        Assert.False(ScreenCoverage.IsCovered(WorkArea, []));
    }
}
