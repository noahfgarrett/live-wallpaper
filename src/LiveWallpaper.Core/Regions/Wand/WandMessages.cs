namespace LiveWallpaper.Core.Regions.Wand;

/// <summary>What the editor says after applying a wand click or stroke.</summary>
public static class WandMessages
{
    private const string NothingGrabbed = "Nothing was grabbed. Try a higher Tolerance.";
    private const string NothingRemoved = "Nothing was removed.";
    private const string RegionLimit = "That would need more than 16 regions; the smallest pieces were left out.";
    private const string Simplified = "The outline was simplified to fit 64 corners.";

    /// <summary>The messages for an outcome, one line each; empty when there is nothing to say.</summary>
    /// <param name="outcome">What <see cref="RegionEditor.ApplyGrab"/> returned.</param>
    /// <param name="isRemove">Whether the click or stroke removed (Alt) rather than added.</param>
    public static IReadOnlyList<string> For(GrabOutcome outcome, bool isRemove)
    {
        switch (outcome)
        {
            case GrabOutcome.Unchanged:
                return [isRemove ? NothingRemoved : NothingGrabbed];
            case GrabOutcome.RegionLimitReached:
                return [RegionLimit];
            case GrabOutcome.Applied applied:
                var lines = new List<string>();
                if (applied.HitRegionLimit)
                {
                    lines.Add(RegionLimit);
                }
                if (applied.WasFullySimplified)
                {
                    lines.Add(Simplified);
                }
                return lines;
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown grab outcome.");
        }
    }
}
