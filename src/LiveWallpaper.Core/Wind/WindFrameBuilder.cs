using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Snow;

namespace LiveWallpaper.Core.Wind;

[StructLayout(LayoutKind.Sequential)]
public struct WindFrameConstants
{
    /// <summary>x, y, width, height of the decoded image (possibly a crop of the source) in target pixels.</summary>
    public Vector4 ImageDest;
    public Vector2 Resolution;

    /// <summary>The phases, in cycles in [0, 1), of the three gust sines; see <see cref="WindGustClock.CyclesPerPeriod"/> for their frequencies.</summary>
    public float Phase0;
    public float Phase1;

    public float Phase2;

    /// <summary>One flutter cycle per <see cref="WindGustClock.FlutterSeconds"/>, in [0, 1).</summary>
    public float FlutterPhase;

    /// <summary>The gust swing in [0, 1]: 0 holds a steady breeze.</summary>
    public float Gusts;
    public float Sway;
    public float Flutter;
    public float Scale;

    /// <summary>How fast a gust front travels across the scene along the arrow, in target pixels per second.</summary>
    public float WaveSpeed;
    public float Padding0;

    /// <summary>Multiplies a target pixel position to give wind-field texture coordinates; the field's cells are WindField.Downscale pixels wide.</summary>
    public Vector2 FieldUvPerPx;
    public Vector2 Padding1;
}

public static class WindFrameBuilder
{
    /// <summary>How fast a gust front travels, in pixels per second per 1080 px of displayed image height. Tuned in the M6 spike.</summary>
    private const double WaveSpeedAtReference = 300;

    /// <param name="clock">The gust clock, already stepped for this frame.</param>
    /// <param name="settings">The wind settings.</param>
    /// <param name="imageDestination">Where the decoded crop lands, in target pixels; the shader samples the photo through it.</param>
    /// <param name="displayedImageHeightPx">The height of the whole displayed source image, in target pixels; it sets the wave speed.</param>
    /// <param name="target">The render target size, in pixels.</param>
    /// <param name="fieldSize">The wind field size, in cells.</param>
    /// <param name="result">Receives the constants.</param>
    public static void Build(WindGustClock clock, WindSettings settings, RectangleF imageDestination, double displayedImageHeightPx, Size target, Size fieldSize, ref WindFrameConstants result)
    {
        result.ImageDest = new Vector4(imageDestination.X, imageDestination.Y, imageDestination.Width, imageDestination.Height);
        result.Resolution = new Vector2(target.Width, target.Height);
        result.Phase0 = (float)clock.Phase0;
        result.Phase1 = (float)clock.Phase1;
        result.Phase2 = (float)clock.Phase2;
        result.FlutterPhase = (float)clock.FlutterPhase;
        result.Gusts = (float)(SnowModel.ClampPct(settings.GustsPct) / 100);
        result.Sway = (float)(SnowModel.ClampPct(settings.SwayPct) / 100);
        result.Flutter = (float)(SnowModel.ClampPct(settings.FlutterPct) / 100);
        result.Scale = (float)(target.Height / (double)SnowModel.ReferenceHeightPx);
        result.WaveSpeed = (float)(WaveSpeedAtReference * displayedImageHeightPx / SnowModel.ReferenceHeightPx);
        result.FieldUvPerPx = new Vector2(
            (float)(1.0 / (WindField.Downscale * (double)Math.Max(1, fieldSize.Width))),
            (float)(1.0 / (WindField.Downscale * (double)Math.Max(1, fieldSize.Height))));
    }
}
