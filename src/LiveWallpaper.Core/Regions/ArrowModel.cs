using LiveWallpaper.Core.Models;

namespace LiveWallpaper.Core.Regions;

/// <summary>The arrow limits shared by water flow and wind.</summary>
public static class ArrowModel
{
    /// <summary>The shortest and longest arrow, in image heights after aspect correction.</summary>
    public const double MinArrow = 0.02;
    public const double MaxArrow = 0.5;

    /// <summary>
    /// Limits the aspect-corrected arrow length to [MinArrow, MaxArrow], then keeps the normalized length within
    /// <see cref="EffectRules.IsValidFlow"/>'s bounds, which win on very tall or wide images. A zero arrow points down.
    /// </summary>
    public static RegionPoint ClampArrow(RegionPoint flow, double imageAspect)
    {
        var length = Math.Sqrt((flow.X * imageAspect * flow.X * imageAspect) + (flow.Y * flow.Y));
        if (length <= 0 || !double.IsFinite(length))
        {
            return new RegionPoint(0, MinArrow);
        }
        var clamped = Math.Clamp(length, MinArrow, MaxArrow);
        var factor = clamped / length;
        return EffectRules.ClampFlow(new RegionPoint(flow.X * factor, flow.Y * factor));
    }
}
