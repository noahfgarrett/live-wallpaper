using System.Runtime.InteropServices;

namespace LiveWallpaper.Windows.Interop;

internal static partial class Dwmapi
{
    public const uint DWMWA_CLOAKED = 14;

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmGetWindowAttribute(nint hWnd, uint attribute, out int value, uint size);
}
