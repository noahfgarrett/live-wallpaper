using System.Diagnostics.CodeAnalysis;

namespace LiveWallpaper.Core.Models;

public sealed record MonitorAssignment(string MonitorId, Guid LibraryItemId, WallpaperScaling Scaling);

public sealed record AppSettings
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    [AllowNull]
    public IReadOnlyList<MonitorAssignment> Monitors
    {
        get;
        init => field = value ?? [];
    } = [];

    public FrameRateMode FrameRate { get; init; } = FrameRateMode.Fps60;

    public WallpaperScaling DefaultScaling { get; init; } = WallpaperScaling.Fill;

    public bool KeepRunningWhenAppCloses { get; init; } = true;

    /// <summary>Check GitHub for a newer build whenever the app opens. Off by default: no network traffic the user didn't ask for.</summary>
    public bool CheckForUpdatesOnOpen { get; init; }

    /// <summary>
    /// Don't offer pre-releases as updates. Off by default, because every release so far is a pre-release. It is stored this way
    /// round because the JSON source generator sets a property missing from the file to false, not to its initializer.
    /// </summary>
    public bool SkipTestBuilds { get; init; }
}
