using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Snow;

namespace LiveWallpaper.Core.Lights;

[StructLayout(LayoutKind.Sequential)]
public struct LightsFrameConstants
{
    /// <summary>x, y, width, height of the whole displayed image in target pixels.</summary>
    public Vector4 ImageDest;
    public Vector2 Resolution;

    /// <summary>The twinkle clock in [0, 1); a bulb's cycles are <c>max(1, round(3600 / (9 × lerp(0.6, 1.4, rand))))</c>.</summary>
    public float TwinklePhase;

    /// <summary>The unscaled time phase in [0, 1), for the shimmer.</summary>
    public float TimePhase;

    /// <summary>In [0, 1].</summary>
    public float Intensity;

    /// <summary>
    /// The twinkle rate, 1 to 10, from <see cref="LightsClock.Rate"/>. The shader divides twinkle-clock seconds by it to
    /// get real seconds, so the rise and decay keep their length at any How often.
    /// </summary>
    public float Rate;

    /// <summary>1 when the Wind effect drew this frame and its field is bound for the bulbs to sway with; else 0. Set by the renderer.</summary>
    public float WindOn;
    public float Padding2;
}

/// <summary>One bulb for the immutable instance buffer. 32 bytes: X, Y, Radius, Seed, then the colour.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct LightInstance
{
    /// <summary>0..1 of the image.</summary>
    public float X;
    public float Y;

    /// <summary>A fraction of the image height.</summary>
    public float Radius;
    public uint Seed;
    public float R;
    public float G;
    public float B;
    public float Padding;
}

public static class LightsFrameBuilder
{
    /// <param name="twinklePhase">The twinkle phase in [0, 1), from <see cref="LightsClock.TwinklePhase"/>.</param>
    /// <param name="timePhase">The time phase in [0, 1), from <see cref="LightsClock.TimePhase"/>.</param>
    /// <param name="settings">The lights settings.</param>
    /// <param name="imageBounds">Where the whole displayed image lands, in target pixels.</param>
    /// <param name="target">The render target size, in pixels.</param>
    /// <param name="result">Receives the constants.</param>
    public static void Build(double twinklePhase, double timePhase, LightsSettings settings, RectangleF imageBounds, Size target, ref LightsFrameConstants result)
    {
        result.ImageDest = new Vector4(imageBounds.X, imageBounds.Y, imageBounds.Width, imageBounds.Height);
        result.Resolution = new Vector2(target.Width, target.Height);
        result.TwinklePhase = (float)twinklePhase;
        result.TimePhase = (float)timePhase;
        result.Intensity = (float)(SnowModel.ClampPct(settings.IntensityPct) / 100);
        result.Rate = (float)LightsClock.Rate(settings.HowOftenPct);
    }

    /// <summary>Writes one instance per bulb into <paramref name="destination"/>.</summary>
    /// <exception cref="ArgumentException">The destination holds fewer than <c>list.Bulbs.Count</c> instances.</exception>
    public static void WriteInstances(LightList list, Span<LightInstance> destination)
    {
        var bulbs = list.Bulbs;
        if (destination.Length < bulbs.Count)
        {
            throw new ArgumentException("The destination is smaller than the bulb list.", nameof(destination));
        }
        for (var i = 0; i < bulbs.Count; i++)
        {
            var bulb = bulbs[i];
            destination[i] = new LightInstance
            {
                X = bulb.X,
                Y = bulb.Y,
                Radius = bulb.Radius,
                Seed = bulb.Seed,
                R = bulb.R,
                G = bulb.G,
                B = bulb.B,
            };
        }
    }
}
