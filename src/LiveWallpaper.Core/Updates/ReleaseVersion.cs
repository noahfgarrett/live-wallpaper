using System.Globalization;
using System.Text.RegularExpressions;

namespace LiveWallpaper.Core.Updates;

/// <summary>
/// The numeric part of a build's version. Release tags are <c>v&lt;major&gt;.&lt;minor&gt;.&lt;patch&gt;</c> with an
/// optional <c>-label</c>; the label is only a name and never takes part in comparisons, so every release bumps the number.
/// </summary>
public readonly partial record struct ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>
{
    private const int ShortCommitLength = 7;

    public static bool TryParseTag(string? tag, out ReleaseVersion version)
    {
        version = default;
        if (tag is null)
        {
            return false;
        }
        var match = TagPattern().Match(tag);
        if (!match.Success
            || !int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(match.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(match.Groups[3].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
        {
            return false;
        }
        version = new ReleaseVersion(major, minor, patch);
        return true;
    }

    /// <summary>Major, minor and build of an assembly version; a missing build counts as 0.</summary>
    public static ReleaseVersion FromAssemblyVersion(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build));

    /// <summary>"0.5.0+a1b2c3d4…" becomes "0.5.0 (a1b2c3d)", for showing the running build in Settings.</summary>
    public static string Describe(string? informationalVersion)
    {
        if (string.IsNullOrEmpty(informationalVersion))
        {
            return "unknown";
        }
        var plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
        if (plus < 0)
        {
            return informationalVersion;
        }
        var commit = informationalVersion[(plus + 1)..];
        return $"{informationalVersion[..plus]} ({commit[..Math.Min(ShortCommitLength, commit.Length)]})";
    }

    public int CompareTo(ReleaseVersion other)
    {
        var major = Major.CompareTo(other.Major);
        if (major != 0)
        {
            return major;
        }
        var minor = Minor.CompareTo(other.Minor);
        return minor != 0 ? minor : Patch.CompareTo(other.Patch);
    }

    public static bool operator <(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) >= 0;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    [GeneratedRegex(@"\Av([0-9]+)\.([0-9]+)\.([0-9]+)(?:-[0-9A-Za-z.-]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();
}
