using LiveWallpaper.Core.Regions.Wand;

namespace LiveWallpaper.Core.Tests.Regions.Wand;

public sealed class WandMessagesTests
{
    [Fact]
    public void UnchangedAdd_SuggestsAHigherTolerance()
    {
        Assert.Equal(["Nothing was grabbed. Try a higher Tolerance."], WandMessages.For(new GrabOutcome.Unchanged(), isRemove: false));
    }

    [Fact]
    public void UnchangedRemove_SaysNothingWasRemoved()
    {
        Assert.Equal(["Nothing was removed."], WandMessages.For(new GrabOutcome.Unchanged(), isRemove: true));
    }

    [Fact]
    public void RegionLimitReached_SaysTheSmallestPiecesWereLeftOut()
    {
        Assert.Equal(
            ["That would need more than 16 regions; the smallest pieces were left out."],
            WandMessages.For(new GrabOutcome.RegionLimitReached(), isRemove: false));
    }

    [Fact]
    public void AppliedWithBothFlags_SaysBothOnALineEach()
    {
        Assert.Equal(
            ["That would need more than 16 regions; the smallest pieces were left out.", "The outline was simplified to fit 64 corners."],
            WandMessages.For(new GrabOutcome.Applied(WasFullySimplified: true, HitRegionLimit: true), isRemove: false));
    }

    [Fact]
    public void AppliedSimplified_SaysTheOutlineWasSimplified()
    {
        Assert.Equal(
            ["The outline was simplified to fit 64 corners."],
            WandMessages.For(new GrabOutcome.Applied(WasFullySimplified: true, HitRegionLimit: false), isRemove: true));
    }

    [Fact]
    public void AppliedCleanly_SaysNothing()
    {
        Assert.Empty(WandMessages.For(new GrabOutcome.Applied(WasFullySimplified: false, HitRegionLimit: false), isRemove: false));
    }
}
