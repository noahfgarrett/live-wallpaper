namespace LiveWallpaper.Core.Regions.Wand;

/// <summary>One completed wand click or brush stroke, ready to apply to the regions.</summary>
/// <param name="Grab">The grabbed pixels on the work image's grid.</param>
/// <param name="StartImage">Where the click or the stroke's first sample was, in normalized image coordinates.</param>
/// <param name="IsRemove">True when the grab removes from regions (Alt) instead of adding.</param>
/// <param name="IsNewRegion">True when an adding grab always becomes new regions (Shift).</param>
/// <param name="GrowPx">How far an adding grab is grown before it is merged, in work pixels: the wind margin, 0 elsewhere.</param>
/// <param name="Limit">The desktop-visible part of the photo on the work image's grid: the growth never reaches past it.</param>
public sealed record WandGrabRequest(PixelMask Grab, RegionPoint StartImage, bool IsRemove, bool IsNewRegion, int GrowPx, PixelRect Limit);

/// <summary>What applying a wand grab did to the regions.</summary>
public abstract record GrabOutcome
{
    private GrabOutcome()
    {
    }

    /// <summary>The regions did not change and no undo step was added.</summary>
    public sealed record Unchanged : GrabOutcome;

    /// <summary>
    /// The grab only had pieces that each needed a new region, and <see cref="RegionSet.MaxRegions"/> regions
    /// already exist: nothing changed and no undo step was added, but the editor still says
    /// "That would need more than 16 regions; the smallest pieces were left out."
    /// </summary>
    public sealed record RegionLimitReached : GrabOutcome;

    /// <summary>The regions changed, as one undo step.</summary>
    /// <param name="WasFullySimplified">
    /// A changed outline could not keep the user's corners and was re-simplified from the grabbed pixels;
    /// the editor says "The outline was simplified to fit 64 corners."
    /// </param>
    /// <param name="HitRegionLimit">
    /// The grab needed more than <see cref="RegionSet.MaxRegions"/> regions and its smallest new pieces were left out;
    /// the editor says "That would need more than 16 regions; the smallest pieces were left out."
    /// </param>
    public sealed record Applied(bool WasFullySimplified, bool HitRegionLimit) : GrabOutcome;
}
