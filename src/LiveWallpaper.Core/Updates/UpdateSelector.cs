namespace LiveWallpaper.Core.Updates;

/// <summary>Chooses which GitHub release, if any, to offer as an update.</summary>
public static class UpdateSelector
{
    public const long MaxDownloadBytes = 1L << 30;

    private const string AssetPrefix = "LiveWallpaper-win-x64-";
    private const string AssetSuffix = ".zip";
    private const string DigestPrefix = "sha256:";
    private const int Sha256HexLength = 64;

    /// <summary>
    /// The highest release newer than <paramref name="running"/> that has exactly one usable zip. Drafts, unparseable tags and,
    /// unless <paramref name="includeTestBuilds"/>, pre-releases are ignored. Null when there is nothing to offer.
    /// </summary>
    public static UpdateOffer? Pick(IReadOnlyList<GitHubRelease> releases, ReleaseVersion running, bool includeTestBuilds)
    {
        UpdateOffer? best = null;
        foreach (var release in releases)
        {
            if (release is null
                || release.Draft
                || (release.Prerelease && !includeTestBuilds)
                || !ReleaseVersion.TryParseTag(release.TagName, out var version)
                || version <= running
                || (best is not null && version <= best.Version))
            {
                continue;
            }
            if (ToOffer(release, version) is { } offer)
            {
                best = offer;
            }
        }
        return best;
    }

    private static UpdateOffer? ToOffer(GitHubRelease release, ReleaseVersion version)
    {
        var zips = release.Assets.Where(IsReleaseZip).ToList();
        if (zips.Count != 1 || release.TagName is not { } tag)
        {
            return null;
        }
        var asset = zips[0];
        if (asset.Size <= 0
            || asset.Size > MaxDownloadBytes
            || ParseDigest(asset.Digest) is not { } sha256
            || HttpsUri(asset.BrowserDownloadUrl) is not { } download
            || HttpsUri(release.HtmlUrl) is not { } page)
        {
            return null;
        }
        var title = string.IsNullOrWhiteSpace(release.Name) ? tag : release.Name.Trim();
        return new UpdateOffer(version, tag, title, page, download, asset.Size, sha256);
    }

    private static bool IsReleaseZip(GitHubAsset asset) =>
        asset?.Name is { } name
        && name.Length > AssetPrefix.Length + AssetSuffix.Length
        && name.StartsWith(AssetPrefix, StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase);

    private static byte[]? ParseDigest(string? digest)
    {
        if (digest is null
            || !digest.StartsWith(DigestPrefix, StringComparison.Ordinal)
            || digest.Length != DigestPrefix.Length + Sha256HexLength)
        {
            return null;
        }
        var hex = digest.AsSpan(DigestPrefix.Length);
        foreach (var c in hex)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return null;
            }
        }
        return Convert.FromHexString(hex);
    }

    private static Uri? HttpsUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;
}
