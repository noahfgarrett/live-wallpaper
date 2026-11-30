using System.Text.Json.Serialization;

namespace LiveWallpaper.Core.Updates;

/// <summary>One entry of GitHub's "list releases" response. Strings are nullable because the response is outside data.</summary>
public sealed record GitHubRelease(string? TagName, string? Name, bool Draft, bool Prerelease, string? HtmlUrl, IReadOnlyList<GitHubAsset>? Assets)
{
    public IReadOnlyList<GitHubAsset> Assets { get; init; } = Assets ?? [];
}

/// <summary>A release file. <see cref="Digest"/> is GitHub's own checksum, <c>sha256:&lt;hex&gt;</c>.</summary>
public sealed record GitHubAsset(string? Name, long Size, string? Digest, string? BrowserDownloadUrl);

/// <summary>A release the app can install: newer than the running build, with one verified-able zip.</summary>
public sealed record UpdateOffer(ReleaseVersion Version, string Tag, string Title, Uri ReleasePage, Uri DownloadUri, long Size, byte[] Sha256);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(IReadOnlyList<GitHubRelease>))]
public sealed partial class UpdateJsonContext : JsonSerializerContext;
