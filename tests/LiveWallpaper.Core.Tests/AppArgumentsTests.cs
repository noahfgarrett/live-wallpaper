namespace LiveWallpaper.Core.Tests;

public sealed class AppArgumentsTests
{
    [Fact]
    public void Parse_NoArguments_OpensLibraryWithoutFinishing()
    {
        Assert.Equal(new AppArguments(OpenSettings: false, FinishUpdatePid: null), AppArguments.Parse([]));
    }

    [Fact]
    public void Parse_PageSettings_OpensSettings()
    {
        Assert.True(AppArguments.Parse(["--page", "settings"]).OpenSettings);
    }

    [Fact]
    public void Parse_FinishUpdate_ReadsProcessId()
    {
        Assert.Equal(1234, AppArguments.Parse(["--finish-update", "1234"]).FinishUpdatePid);
    }

    [Theory]
    [InlineData("x")]
    [InlineData("-5")]
    [InlineData("0")]
    [InlineData("99999999999")]
    public void Parse_FinishUpdate_IgnoresBadProcessId(string pid)
    {
        Assert.Null(AppArguments.Parse(["--finish-update", pid]).FinishUpdatePid);
    }

    [Fact]
    public void Parse_FinishUpdate_WithoutValue_IsIgnored()
    {
        Assert.Null(AppArguments.Parse(["--finish-update"]).FinishUpdatePid);
    }

    [Fact]
    public void Parse_BothFlags_SetsBoth()
    {
        var args = AppArguments.Parse(["--finish-update", "77", "--page", "settings"]);

        Assert.True(args.OpenSettings);
        Assert.Equal(77, args.FinishUpdatePid);
    }

    [Fact]
    public void Parse_UnknownArguments_AreIgnored()
    {
        Assert.Equal(new AppArguments(false, null), AppArguments.Parse(["--page", "library", "--verbose"]));
    }
}
