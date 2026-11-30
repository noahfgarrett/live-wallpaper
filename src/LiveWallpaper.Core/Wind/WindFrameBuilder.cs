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

    /// <summary>The rock phase in cycles in [0, 1); see <see cref="WindGustClock.RockCyclesPerPeriod"/>.</summary>
    public float RockPhase;

    /// <summary>Multiplies a target pixel position to give wind-field texture coordinates; the field's cells are WindField.Downscale pixels wide.</summary>
    public Vector2 FieldUvPerPx;

    /// <summary>The rock frequency in cycles per second (whole cycles per period over the period), for the travel delay.</summary>
    public float RockHz;

    /// <summary>The rocking amplitude as a share of the peak sway, before the gust scaling (0.4 + 0.6 g).</summary>
    public float RockAmp;

    /// <summary>The size, in pixels at 1080 p, of the noise cells that put neighbouring branches out of step.</summary>
    public float BranchCell;

    /// <summary>How many rock cycles of phase the branch noise spreads across branches.</summary>
    public float BranchSpread;

    /// <summary>
    /// The unit direction, on screen, gust fronts travel in across every region (<see cref="WindImage.Travel"/>). One
    /// direction for the whole field keeps the gust and rock phases one smooth wave where regions blend.
    /// </summary>
    public Vector2 Travel;

    /// <summary>
    /// How much the rock's spatial phase is slowed, in (0, 1]: the default arrow's peak sway (0.12 ×
    /// WindField.AmplitudePerArrow × displayed image height) over the field's largest peak, at most 1. The offset's
    /// gradient is about the rock's amplitude times its spatial phase gradient, so a field with a longer arrow slows the
    /// phase by the same factor and never folds; at the default arrow and shorter ones it is 1 and the rock is unchanged.
    /// One value for the whole field, so the phase never varies with a blended peak.
    /// </summary>
    public float RockSlope;
    public float Padding0;
    public float Padding1;
    public float Padding2;
}

public static class WindFrameBuilder
{
    /// <summary>How fast a gust front travels, in pixels per second per 1080 px of displayed image height. Tuned in the M6 spike.</summary>
    private const double WaveSpeedAtReference = 300;

    // The rocking sway, tuned in the M6 spike (v2). Its spatial phase (the travel delay and the branch spread) sets the
    // offset's sideways gradient. At the default arrow that stays far from folding at every slider setting; a field with
    // longer arrows slows the spatial phase by RockSlope, and WindField.Build caps steep arrows on short regions.
    // Raising BranchCell's frequency or BranchSpread brings folding back; check with a fold model first.
    private const double RockAmp = 0.55;
    private const double BranchCellAtReference = 120;
    private const double BranchSpread = 0.35;

    /// <summary>The default arrow's length in image heights after aspect correction (EffectRules.DefaultFlowFor Wind, sideways).</summary>
    private const double DefaultArrowLength = 0.12;

    /// <param name="clock">The gust clock, already stepped for this frame.</param>
    /// <param name="settings">The wind settings.</param>
    /// <param name="imageDestination">Where the decoded crop lands, in target pixels; the shader samples the photo through it.</param>
    /// <param name="displayedImageHeightPx">The height of the whole displayed source image, in target pixels; it sets the wave speed.</param>
    /// <param name="target">The render target size, in pixels.</param>
    /// <param name="fieldSize">The wind field size, in cells.</param>
    /// <param name="travel">The field's gust travel direction (<see cref="WindImage.Travel"/>).</param>
    /// <param name="maxPeakPx">The field's largest peak sway, in target pixels (<see cref="WindImage.MaxPeak"/>).</param>
    /// <param name="result">Receives the constants.</param>
    public static void Build(WindGustClock clock, WindSettings settings, RectangleF imageDestination, double displayedImageHeightPx, Size target, Size fieldSize, Vector2 travel, double maxPeakPx, ref WindFrameConstants result)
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
        result.RockPhase = (float)clock.RockPhase;
        result.RockHz = (float)(WindGustClock.RockCyclesPerPeriod / WindGustClock.PeriodSeconds);
        result.RockAmp = (float)RockAmp;
        result.BranchCell = (float)BranchCellAtReference;
        result.BranchSpread = (float)BranchSpread;
        var defaultPeakPx = DefaultArrowLength * WindField.AmplitudePerArrow * displayedImageHeightPx;
        result.RockSlope = maxPeakPx > defaultPeakPx ? (float)(defaultPeakPx / maxPeakPx) : 1f;
        result.Travel = travel;
        result.FieldUvPerPx = new Vector2(
            (float)(1.0 / (WindField.Downscale * (double)Math.Max(1, fieldSize.Width))),
            (float)(1.0 / (WindField.Downscale * (double)Math.Max(1, fieldSize.Height))));
    }
}
