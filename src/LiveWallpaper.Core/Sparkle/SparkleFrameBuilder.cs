using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Snow;

namespace LiveWallpaper.Core.Sparkle;

[StructLayout(LayoutKind.Sequential)]
public struct SparkleFrameConstants
{
    /// <summary>x, y, width, height of the displayed image in target pixels.</summary>
    public Vector4 ImageDest;
    public Vector2 Resolution;

    /// <summary>The time phase in [0, 1); cell cycles are whole numbers per 3600 s.</summary>
    public float TimePhase;

    /// <summary>The target height over <see cref="SnowModel.ReferenceHeightPx"/>.</summary>
    public float Scale;

    /// <summary>In [0, 1]; a cell glints when its random value is below <c>Amount × 0.35</c>.</summary>
    public float Amount;

    /// <summary>Brightness / 100 × 1.2.</summary>
    public float Intensity;

    /// <summary>1 when there are no sparkle regions, so the shader lets glints land everywhere; otherwise 0.</summary>
    public uint NoRegions;
    public float Padding;
}

public static class SparkleFrameBuilder
{
    private const double IntensityScale = 1.2;

    /// <param name="timePhase">The time phase in [0, 1), from <see cref="SparkleClock.TimePhase"/>.</param>
    /// <param name="settings">The sparkle settings.</param>
    /// <param name="imageBounds">Where the whole displayed image lands, in target pixels.</param>
    /// <param name="target">The render target size, in pixels.</param>
    /// <param name="hasRegions">Whether any sparkle regions exist.</param>
    /// <param name="result">Receives the constants.</param>
    public static void Build(double timePhase, SparkleSettings settings, RectangleF imageBounds, Size target, bool hasRegions, ref SparkleFrameConstants result)
    {
        result.ImageDest = new Vector4(imageBounds.X, imageBounds.Y, imageBounds.Width, imageBounds.Height);
        result.Resolution = new Vector2(target.Width, target.Height);
        result.TimePhase = (float)timePhase;
        result.Scale = (float)(target.Height / (double)SnowModel.ReferenceHeightPx);
        result.Amount = (float)(SnowModel.ClampPct(settings.AmountPct) / 100);
        result.Intensity = (float)(SnowModel.ClampPct(settings.BrightnessPct) / 100 * IntensityScale);
        result.NoRegions = hasRegions ? 0u : 1u;
    }
}
