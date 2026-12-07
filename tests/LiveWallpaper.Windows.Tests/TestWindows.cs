using System.Diagnostics;
using System.Drawing;
using LiveWallpaper.Windows.Interop;

namespace LiveWallpaper.Windows.Tests;

/// <summary>Plain top-level windows for coverage and window-event tests, built from the system "Static" class.</summary>
internal static class TestWindows
{
    private const long WsOverlappedWindow = 0x00CF0000L;

    public static nint CreatePopup(Rectangle bounds, long exStyle = 0) =>
        Create(bounds, User32.WS_POPUP | User32.WS_VISIBLE, exStyle);

    public static nint CreateOverlapped(Rectangle bounds) => Create(bounds, WsOverlappedWindow | User32.WS_VISIBLE, 0);

    /// <summary>Dispatches this thread's messages until <paramref name="isDone"/> is true or <paramref name="timeout"/> passes.</summary>
    public static bool PumpUntil(Func<bool> isDone, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (!isDone())
        {
            if (watch.Elapsed > timeout)
            {
                return false;
            }
            while (User32.PeekMessage(out var msg, 0, 0, 0, User32.PM_REMOVE))
            {
                User32.TranslateMessage(msg);
                User32.DispatchMessage(msg);
            }
            Thread.Sleep(5);
        }
        return true;
    }

    private static nint Create(Rectangle bounds, long style, long exStyle)
    {
        var handle = User32.CreateWindowEx((uint)exStyle, "Static", "Live Wallpaper test window", unchecked((uint)style),
            bounds.X, bounds.Y, bounds.Width, bounds.Height, 0, 0, Kernel32.GetModuleHandle(null), 0);
        Assert.NotEqual(0, handle);
        return handle;
    }
}
