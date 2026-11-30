using System.Text.Json;
using LiveWallpaper.Core.Updates;

namespace LiveWallpaper.Core.Tests.Updates;

public sealed class UpdateSelectorTests
{
    private static readonly string GoodDigest = "sha256:" + string.Concat(Enumerable.Repeat("0f", 32));

    private static IReadOnlyList<GitHubRelease> Fixture()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "releases.json"));
        var releases = JsonSerializer.Deserialize(json, UpdateJsonContext.Default.IReadOnlyListGitHubRelease);
        Assert.NotNull(releases);
        return releases;
    }

    private static GitHubAsset Asset(string tag, long size = 1000, string? digest = null, string? url = null) =>
        new($"LiveWallpaper-win-x64-{tag}.zip", size, digest ?? GoodDigest,
            url ?? $"https://github.com/noahfgarrett/live-wallpaper/releases/download/{tag}/LiveWallpaper-win-x64-{tag}.zip");

    private static GitHubRelease Release(string tag, bool prerelease = false, string? name = null, string? page = null, params GitHubAsset[] assets) =>
        new(tag, name, Draft: false, prerelease, page ?? $"https://github.com/noahfgarrett/live-wallpaper/releases/tag/{tag}", assets);

    private static readonly ReleaseVersion V050 = new(0, 5, 0);

    [Fact]
    public void Deserialize_ReadsRealResponseShape()
    {
        var releases = Fixture();

        Assert.Equal(8, releases.Count);
        var real = releases.Single(r => r.TagName == "v0.4.1-m5");
        Assert.True(real.Prerelease);
        Assert.False(real.Draft);
        Assert.StartsWith("sha256:", real.Assets[0].Digest, StringComparison.Ordinal);
        Assert.Equal(67369919, real.Assets[0].Size);
    }

    [Fact]
    public void Deserialize_TreatsMissingAssetsAsEmpty()
    {
        var releases = JsonSerializer.Deserialize("""[{"tag_name":"v1.0.0","draft":false,"prerelease":false,"html_url":"https://x"}]""", UpdateJsonContext.Default.IReadOnlyListGitHubRelease);

        Assert.NotNull(releases);
        Assert.Empty(releases[0].Assets);
    }

    [Fact]
    public void Pick_OffersTheHighestNewerRelease()
    {
        var offer = UpdateSelector.Pick(Fixture(), new ReleaseVersion(0, 3, 1), includeTestBuilds: true);

        Assert.NotNull(offer);
        Assert.Equal(new ReleaseVersion(0, 4, 1), offer.Version);
        Assert.Equal("v0.4.1-m5", offer.Tag);
    }

    [Theory]
    [InlineData(0, 4, 1)]
    [InlineData(0, 9, 0)]
    public void Pick_ReturnsNullWhenRunningIsNewest(int major, int minor, int patch)
    {
        Assert.Null(UpdateSelector.Pick(Fixture(), new ReleaseVersion(major, minor, patch), includeTestBuilds: true));
    }

    [Fact]
    public void Pick_SkipsPrereleasesWhenTestBuildsOff()
    {
        Assert.Null(UpdateSelector.Pick(Fixture(), new ReleaseVersion(0, 1, 0), includeTestBuilds: false));
    }

    [Fact]
    public void Pick_OffersStableReleaseWithTestBuildsOff()
    {
        var releases = Fixture().Append(Release("v0.6.0", assets: Asset("v0.6.0"))).ToList();

        Assert.Equal(new ReleaseVersion(0, 6, 0), UpdateSelector.Pick(releases, V050, includeTestBuilds: false)?.Version);
    }

    [Fact]
    public void Pick_IgnoresDrafts()
    {
        var offer = UpdateSelector.Pick(Fixture(), new ReleaseVersion(0, 4, 0), includeTestBuilds: true);

        Assert.Equal("v0.4.1-m5", offer?.Tag);
    }

    [Fact]
    public void Pick_IgnoresUnparseableTags()
    {
        IReadOnlyList<GitHubRelease> releases = [Release("nightly", assets: Asset("nightly"))];

        Assert.Null(UpdateSelector.Pick(releases, V050, includeTestBuilds: true));
    }

    [Fact]
    public void Pick_FallsBackWhenNewestHasNoUsableAsset()
    {
        var other = new GitHubAsset("LiveWallpaper-win-x64-v0.7.0-b.zip", 1000, GoodDigest, "https://example.com/b.zip");
        IReadOnlyList<GitHubRelease> releases =
        [
            Release("v0.6.0", assets: Asset("v0.6.0")),
            Release("v0.7.0"),
            Release("v0.7.1", assets: [Asset("v0.7.1"), other]),
            Release("v0.7.2", assets: Asset("v0.7.2", digest: "")),
            Release("v0.7.3", assets: Asset("v0.7.3", digest: "md5:" + new string('0', 32))),
            Release("v0.7.4", assets: Asset("v0.7.4", digest: "sha256:" + new string('z', 64))),
            Release("v0.7.5", assets: Asset("v0.7.5", digest: "sha256:abc")),
            Release("v0.7.6", assets: new GitHubAsset("Something-else.zip", 1000, GoodDigest, "https://example.com/a.zip")),
        ];

        Assert.Equal("v0.6.0", UpdateSelector.Pick(releases, V050, includeTestBuilds: true)?.Tag);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData((1L << 30) + 1)]
    public void Pick_RejectsNonPositiveOrOversizeAssets(long size)
    {
        IReadOnlyList<GitHubRelease> releases = [Release("v0.6.0", assets: Asset("v0.6.0", size: size))];

        Assert.Null(UpdateSelector.Pick(releases, V050, includeTestBuilds: true));
    }

    [Theory]
    [InlineData("http://github.com/a.zip", null)]
    [InlineData("not a url", null)]
    [InlineData(null, "http://github.com/notes")]
    public void Pick_RejectsNonHttpsUrls(string? download, string? page)
    {
        IReadOnlyList<GitHubRelease> releases = [Release("v0.6.0", page: page, assets: Asset("v0.6.0", url: download))];

        Assert.Null(UpdateSelector.Pick(releases, V050, includeTestBuilds: true));
    }

    [Fact]
    public void Pick_DecodesDigestAndFillsOffer()
    {
        var hex = string.Concat(Enumerable.Range(0, 32).Select(i => i.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
        IReadOnlyList<GitHubRelease> releases = [Release("v0.6.0-x", name: "  ", assets: Asset("v0.6.0-x", size: 4321, digest: "sha256:" + hex))];

        var offer = UpdateSelector.Pick(releases, V050, includeTestBuilds: true);

        Assert.NotNull(offer);
        Assert.Equal(Convert.FromHexString(hex), offer.Sha256);
        Assert.Equal("v0.6.0-x", offer.Title);
        Assert.Equal(4321, offer.Size);
        Assert.Equal("https://github.com/noahfgarrett/live-wallpaper/releases/tag/v0.6.0-x", offer.ReleasePage.AbsoluteUri);
        Assert.EndsWith("LiveWallpaper-win-x64-v0.6.0-x.zip", offer.DownloadUri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public void Pick_UsesReleaseNameAsTitle()
    {
        IReadOnlyList<GitHubRelease> releases = [Release("v0.6.0", name: "Updater", assets: Asset("v0.6.0"))];

        Assert.Equal("Updater", UpdateSelector.Pick(releases, V050, includeTestBuilds: true)?.Title);
    }
}
