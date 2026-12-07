using LiveWallpaper.Core.Rendering;

namespace LiveWallpaper.Core.Tests;

public sealed class WindowedAverageTests
{
    [Fact]
    public void Average_IsNullUntilTheFirstSecondCompletes()
    {
        var average = new WindowedAverage();
        average.Add(4, 0.1);
        average.Add(6, 0.5);

        Assert.Null(average.Average(0.6));
    }

    [Fact]
    public void Average_IsTheMeanOfTheLastCompletedSecond()
    {
        var average = new WindowedAverage();
        average.Add(4, 0.0);
        average.Add(6, 0.5);
        average.Add(8, 1.0);
        average.Add(100, 1.5);

        Assert.Equal(6, average.Average(1.5)!.Value, 6);
    }

    [Fact]
    public void Average_GoesStaleWhenNothingIsMeasuredForTwoSeconds()
    {
        var average = new WindowedAverage();
        average.Add(4, 0.0);
        average.Add(6, 1.0);

        Assert.NotNull(average.Average(2.9));
        Assert.Null(average.Average(3.1));
    }

    [Fact]
    public void Peak_IsTheLargestValueOfTheLastCompletedSecond()
    {
        var average = new WindowedAverage();
        average.Add(4, 0.0);
        average.Add(9, 0.4);
        average.Add(6, 0.8);
        average.Add(1, 1.0);

        Assert.Equal(9, average.Peak(1.0)!.Value, 6);
    }
}
