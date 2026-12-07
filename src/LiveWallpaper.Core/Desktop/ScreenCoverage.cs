using System.Drawing;

namespace LiveWallpaper.Core.Desktop;

/// <summary>A top-level window as the coverage check sees it.</summary>
/// <param name="Bounds">The window's rectangle in screen pixels, including any invisible resize border.</param>
/// <param name="IsVisible">WS_VISIBLE is set.</param>
/// <param name="IsMinimized">The window is minimized.</param>
/// <param name="IsCloaked">Hidden by the window manager while still "visible": windows on another virtual desktop, suspended Store apps.</param>
/// <param name="IsClickThrough">WS_EX_TRANSPARENT: an overlay that mouse clicks pass through, usually see-through.</param>
/// <param name="IsToolWindow">WS_EX_TOOLWINDOW: palettes and overlays, which don't stand for an app filling the screen.</param>
/// <param name="IsShell">The desktop itself (Progman, WorkerW), which the wallpaper draws into.</param>
public readonly record struct TopLevelWindow(Rectangle Bounds, bool IsVisible, bool IsMinimized, bool IsCloaked,
    bool IsClickThrough, bool IsToolWindow, bool IsShell);

/// <summary>Decides whether a screen's wallpaper is hidden, so the engine can stop drawing it.</summary>
public static class ScreenCoverage
{
    /// <summary>
    /// True when one window in front of the desktop covers the whole <paramref name="workArea"/> (the screen minus the
    /// taskbar): a maximized or full-screen window. Several windows that together fill the screen don't count, so the
    /// wallpaper never freezes in a gap.
    /// </summary>
    /// <param name="workArea">The screen's work area in screen pixels.</param>
    /// <param name="windows">Front to back, as EnumWindows lists them. Windows behind the desktop (after Show desktop) don't count.</param>
    public static bool IsCovered(Rectangle workArea, IReadOnlyList<TopLevelWindow> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return false;
        }
        foreach (var window in windows)
        {
            if (window.IsShell && window.IsVisible)
            {
                return false;
            }
            if (Covers(window, workArea))
            {
                return true;
            }
        }
        return false;
    }

    private static bool Covers(in TopLevelWindow window, Rectangle workArea) =>
        window.IsVisible
        && !window.IsMinimized
        && !window.IsCloaked
        && !window.IsClickThrough
        && !window.IsToolWindow
        && window.Bounds.Contains(workArea);
}
