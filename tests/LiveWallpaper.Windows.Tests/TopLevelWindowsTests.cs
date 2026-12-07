using System.Drawing;
using LiveWallpaper.Core.Desktop;
using LiveWallpaper.Windows.Interop;

namespace LiveWallpaper.Windows.Tests;

[Collection(WindowEventCollection.Name)]
public sealed class TopLevelWindowsTests
{
    private static MonitorInfo Primary() => MonitorEnumerator.Enumerate().Single(m => m.IsPrimary);

    [Fact]
    public void AFullScreenWindow_CoversItsScreen()
    {
        WindowsOnly.Require();
        var primary = Primary();
        var window = TestWindows.CreatePopup(primary.Bounds);
        try
        {
            var described = TopLevelWindows.Describe(window);

            Assert.NotNull(described);
            Assert.Equal(primary.Bounds, described.Value.Bounds);
            Assert.True(described.Value.IsVisible);
            Assert.False(described.Value.IsMinimized);
            Assert.False(described.Value.IsCloaked);
            Assert.False(described.Value.IsToolWindow);
            Assert.False(described.Value.IsShell);
            Assert.True(ScreenCoverage.IsCovered(primary.WorkArea, TopLevelWindows.EnumerateVisible()));
        }
        finally
        {
            User32.DestroyWindow(window);
        }
    }

    [Fact]
    public void AMinimizedWindow_IsReportedMinimized()
    {
        WindowsOnly.Require();
        var window = TestWindows.CreateOverlapped(new Rectangle(100, 100, 400, 300));
        try
        {
            User32.ShowWindow(window, User32.SW_MINIMIZE);

            Assert.True(TopLevelWindows.Describe(window)?.IsMinimized);
        }
        finally
        {
            User32.DestroyWindow(window);
        }
    }

    [Fact]
    public void AClickThroughToolWindow_IsReportedAsBoth()
    {
        WindowsOnly.Require();
        var window = TestWindows.CreatePopup(new Rectangle(100, 100, 400, 300), User32.WS_EX_TOOLWINDOW | User32.WS_EX_TRANSPARENT);
        try
        {
            var described = TopLevelWindows.Describe(window);

            Assert.True(described?.IsToolWindow);
            Assert.True(described?.IsClickThrough);
        }
        finally
        {
            User32.DestroyWindow(window);
        }
    }

    [Fact]
    public void ADestroyedWindow_IsNotDescribed()
    {
        WindowsOnly.Require();
        var window = TestWindows.CreatePopup(new Rectangle(100, 100, 400, 300));
        User32.DestroyWindow(window);

        Assert.Null(TopLevelWindows.Describe(window));
    }

    [Fact]
    public void TheDesktopWindow_IsReportedAsShell()
    {
        WindowsOnly.Require();
        var progman = User32.FindWindow(DesktopLayoutClassifier.ProgmanClass, null);
        Assert.SkipWhen(progman == 0, "No desktop (Progman) window in this session.");

        Assert.True(TopLevelWindows.Describe(progman)?.IsShell);
    }

    [Fact]
    public void EnumerateVisible_LeavesOutHiddenWindows()
    {
        WindowsOnly.Require();

        Assert.All(TopLevelWindows.EnumerateVisible(), w => Assert.True(w.IsVisible));
    }
}
