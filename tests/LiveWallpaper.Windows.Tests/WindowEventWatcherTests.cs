using System.Drawing;
using LiveWallpaper.Windows.Interop;

namespace LiveWallpaper.Windows.Tests;

/// <summary>Window-event tests run one at a time: the watcher is one per process, and they create top-level windows.</summary>
public static class WindowEventCollection
{
    public const string Name = "Window events";
}

[Collection(WindowEventCollection.Name)]
public sealed class WindowEventWatcherTests
{
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public void ShowingAWindow_CallsBack()
    {
        WindowsOnly.Require();
        var calls = 0;
        using var watcher = new WindowEventWatcher(() => calls++);
        Assert.True(watcher.HookCount > 0);

        var window = TestWindows.CreatePopup(new Rectangle(100, 100, 400, 300));
        try
        {
            Assert.True(TestWindows.PumpUntil(() => calls > 0, EventTimeout));
        }
        finally
        {
            User32.DestroyWindow(window);
        }
    }

    [Fact]
    public void MinimizingAWindow_CallsBack()
    {
        WindowsOnly.Require();
        var window = TestWindows.CreateOverlapped(new Rectangle(100, 100, 400, 300));
        try
        {
            var calls = 0;
            using var watcher = new WindowEventWatcher(() => calls++);
            TestWindows.PumpUntil(() => false, TimeSpan.FromMilliseconds(100));
            calls = 0;

            User32.ShowWindow(window, User32.SW_MINIMIZE);

            Assert.True(TestWindows.PumpUntil(() => calls > 0, EventTimeout));
        }
        finally
        {
            User32.DestroyWindow(window);
        }
    }

    [Fact]
    public void ASecondWatcher_IsRefused()
    {
        WindowsOnly.Require();
        using var watcher = new WindowEventWatcher(() => { });

        Assert.Throws<InvalidOperationException>(() => new WindowEventWatcher(() => { }));
    }

    [Fact]
    public void AfterDispose_ANewWatcherCanStart()
    {
        WindowsOnly.Require();
        new WindowEventWatcher(() => { }).Dispose();

        using var next = new WindowEventWatcher(() => { });

        Assert.True(next.HookCount > 0);
    }
}
