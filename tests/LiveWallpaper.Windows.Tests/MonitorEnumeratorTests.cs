namespace LiveWallpaper.Windows.Tests;

public sealed class MonitorEnumeratorTests
{
    [Fact]
    public void Enumerate_ReturnsAtLeastOneMonitorWithNonEmptyBounds()
    {
        WindowsOnly.Require();

        var monitors = MonitorEnumerator.Enumerate();

        Assert.NotEmpty(monitors);
        Assert.All(monitors, m => Assert.False(m.Bounds.IsEmpty));
        Assert.All(monitors, m => Assert.False(string.IsNullOrWhiteSpace(m.Id)));
    }

    [Fact]
    public void Enumerate_ReportsAWorkAreaInsideEachScreen()
    {
        WindowsOnly.Require();

        Assert.All(MonitorEnumerator.Enumerate(), m =>
        {
            Assert.False(m.WorkArea.IsEmpty);
            Assert.True(m.Bounds.Contains(m.WorkArea));
        });
    }

    [Fact]
    public void Enumerate_ReportsExactlyOnePrimaryMonitor()
    {
        WindowsOnly.Require();

        Assert.Single(MonitorEnumerator.Enumerate(), m => m.IsPrimary);
    }
}
