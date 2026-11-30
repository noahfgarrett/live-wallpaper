using LiveWallpaper.Core.Updates;

namespace LiveWallpaper.Core.Tests.Updates;

public sealed class ReleaseVersionTests
{
    [Theory]
    [InlineData("v0.5.0", 0, 5, 0)]
    [InlineData("v0.4.0-m5", 0, 4, 0)]
    [InlineData("v1.12.3-test.2", 1, 12, 3)]
    public void TryParseTag_AcceptsTagsWithOptionalLabel(string tag, int major, int minor, int patch)
    {
        Assert.True(ReleaseVersion.TryParseTag(tag, out var version));
        Assert.Equal(new ReleaseVersion(major, minor, patch), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0.5.0")]
    [InlineData("v0.5")]
    [InlineData("v0.5.0.1")]
    [InlineData("v0.5.0-")]
    [InlineData("v99999999999.0.0")]
    [InlineData(" v0.5.0")]
    [InlineData("v0.5.0-m 5")]
    [InlineData("v0.5.0\n")]
    public void TryParseTag_RejectsAnythingElse(string? tag)
    {
        Assert.False(ReleaseVersion.TryParseTag(tag, out _));
    }

    [Fact]
    public void Compare_IgnoresLabels()
    {
        Assert.True(ReleaseVersion.TryParseTag("v0.4.0-m9", out var m9));
        Assert.True(ReleaseVersion.TryParseTag("v0.4.0-m10", out var m10));

        Assert.Equal(m9, m10);
        Assert.Equal(0, m9.CompareTo(m10));
    }

    [Fact]
    public void Compare_OrdersNumerically()
    {
        Assert.True(new ReleaseVersion(0, 10, 0) > new ReleaseVersion(0, 9, 9));
        Assert.True(new ReleaseVersion(0, 3, 1) > new ReleaseVersion(0, 3, 0));
        Assert.True(new ReleaseVersion(1, 0, 0) > new ReleaseVersion(0, 99, 99));
        Assert.True(new ReleaseVersion(0, 4, 0) <= new ReleaseVersion(0, 4, 0));
        Assert.True(new ReleaseVersion(0, 4, 0) < new ReleaseVersion(0, 4, 1));
    }

    [Fact]
    public void FromAssemblyVersion_UsesMajorMinorBuild()
    {
        Assert.Equal(new ReleaseVersion(0, 5, 0), ReleaseVersion.FromAssemblyVersion(new Version(0, 5, 0, 0)));
        Assert.Equal(new ReleaseVersion(2, 1, 0), ReleaseVersion.FromAssemblyVersion(new Version(2, 1)));
    }

    [Fact]
    public void ToString_IsDottedNumbers()
    {
        Assert.Equal("0.5.1", new ReleaseVersion(0, 5, 1).ToString());
    }

    [Theory]
    [InlineData("0.5.0+a1b2c3d4e5f6", "0.5.0 (a1b2c3d)")]
    [InlineData("0.5.0+abc", "0.5.0 (abc)")]
    [InlineData("0.5.0", "0.5.0")]
    [InlineData("", "unknown")]
    [InlineData(null, "unknown")]
    public void Describe_ShowsVersionAndShortCommit(string? informational, string expected)
    {
        Assert.Equal(expected, ReleaseVersion.Describe(informational));
    }

    [Fact]
    public void BuiltAssemblies_CarryTheProjectVersion()
    {
        var version = typeof(ReleaseVersion).Assembly.GetName().Version;

        Assert.NotNull(version);
        Assert.Equal(new ReleaseVersion(0, 5, 0), ReleaseVersion.FromAssemblyVersion(version));
    }
}
