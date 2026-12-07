using System.Drawing;

namespace LiveWallpaper.Windows;

/// <summary>A display. <c>WorkArea</c> is the screen minus the taskbar; both rectangles are in screen pixels.</summary>
public sealed record MonitorInfo(string Id, string DeviceName, Rectangle Bounds, uint Dpi, bool IsPrimary, double RefreshHz, Rectangle WorkArea);
