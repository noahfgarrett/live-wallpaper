using System.Runtime.InteropServices;
using LiveWallpaper.Core.Desktop;
using LiveWallpaper.Windows.Interop;

namespace LiveWallpaper.Windows;

/// <summary>Lists the visible top-level windows, for deciding which screens' wallpapers are hidden.</summary>
public static unsafe class TopLevelWindows
{
    /// <summary>The visible top-level windows, front to back. Hidden windows are left out: they can't cover anything.</summary>
    public static IReadOnlyList<TopLevelWindow> EnumerateVisible()
    {
        var handles = new List<nint>();
        var gc = GCHandle.Alloc(handles);
        try
        {
            User32.EnumWindows(&OnWindow, GCHandle.ToIntPtr(gc));
        }
        finally
        {
            gc.Free();
        }

        var windows = new List<TopLevelWindow>(handles.Count);
        foreach (var handle in handles)
        {
            if (Describe(handle) is { } window)
            {
                windows.Add(window);
            }
        }
        return windows;
    }

    /// <summary>The window's state as the coverage check sees it; null once the window is gone.</summary>
    public static TopLevelWindow? Describe(nint hwnd)
    {
        if (!User32.GetWindowRect(hwnd, out var rect))
        {
            return null;
        }
        var exStyle = (long)User32.GetWindowLongPtr(hwnd, User32.GWL_EXSTYLE);
        var className = User32.GetClassName(hwnd);
        return new TopLevelWindow(
            rect.ToRectangle(),
            IsVisible: User32.IsWindowVisible(hwnd),
            IsMinimized: User32.IsIconic(hwnd),
            IsCloaked: IsCloaked(hwnd),
            IsClickThrough: (exStyle & User32.WS_EX_TRANSPARENT) != 0,
            IsToolWindow: (exStyle & User32.WS_EX_TOOLWINDOW) != 0,
            IsShell: className is DesktopLayoutClassifier.ProgmanClass or DesktopLayoutClassifier.WorkerWClass);
    }

    private static bool IsCloaked(nint hwnd) =>
        Dwmapi.DwmGetWindowAttribute(hwnd, Dwmapi.DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    [UnmanagedCallersOnly]
    private static int OnWindow(nint hwnd, nint data)
    {
        if (User32.IsWindowVisible(hwnd) && GCHandle.FromIntPtr(data).Target is List<nint> list)
        {
            list.Add(hwnd);
        }
        return 1;
    }
}
