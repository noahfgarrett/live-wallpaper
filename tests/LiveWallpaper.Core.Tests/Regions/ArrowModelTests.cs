using LiveWallpaper.Core.Regions;

namespace LiveWallpaper.Core.Tests.Regions;

public sealed class ArrowModelTests
{
    [Fact]
    public void ArrowModel_MatchesPreviousWaterClamp()
    {
        // Expected values are the pre-move WaterModel.ClampArrow results for the same inputs.
        (RegionPoint Input, double Aspect, RegionPoint Expected)[] table =
        [
            (new RegionPoint(0, 0), 1.5, new RegionPoint(0, 0.02)),
            (new RegionPoint(0.9, 0), 2, new RegionPoint(0.25, 0)),
            (new RegionPoint(0, 0.001), 1, new RegionPoint(0, 0.02)),
            (new RegionPoint(0.05, 0.1), 1, new RegionPoint(0.05, 0.1)),
            (new RegionPoint(0, -0.9), 1, new RegionPoint(0, -0.5)),
            (new RegionPoint(double.NaN, 0.1), 1, new RegionPoint(0, 0.02)),
        ];

        foreach (var (input, aspect, expected) in table)
        {
            var actual = ArrowModel.ClampArrow(input, aspect);
            Assert.Equal(expected.X, actual.X, 9);
            Assert.Equal(expected.Y, actual.Y, 9);
        }
        Assert.Equal(0.02, ArrowModel.MinArrow);
        Assert.Equal(0.5, ArrowModel.MaxArrow);
    }
}
