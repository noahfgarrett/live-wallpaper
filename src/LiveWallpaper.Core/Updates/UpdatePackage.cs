using System.IO.Compression;
using System.Reflection;
using LiveWallpaper.Core.Diagnostics;

namespace LiveWallpaper.Core.Updates;

/// <summary>Checks a downloaded release zip and extracts it into a staging folder. Nothing outside the staging folder is touched.</summary>
public static class UpdatePackage
{
    public const int MaxEntries = 2000;
    public const long MaxExpandedBytes = 2L << 30;

    public static readonly IReadOnlyList<string> RequiredFiles = ["LiveWallpaper.exe", "LiveWallpaper.dll", "LiveWallpaper.Engine.exe"];

    private const string VersionedAssembly = "LiveWallpaper.dll";

    /// <summary>
    /// Validates <paramref name="zipPath"/> and extracts it into <paramref name="stagingDirectory"/> (replacing what is there).
    /// Null means extracted and checked; on any failure the staging folder is removed.
    /// </summary>
    public static UpdateFailure? Extract(string zipPath, string stagingDirectory, ReleaseVersion expected,
        int maxEntries = MaxEntries, long maxExpandedBytes = MaxExpandedBytes)
    {
        var staging = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingDirectory));
        UpdateFailure? result;
        try
        {
            result = ExtractCore(zipPath, staging, expected, maxEntries, maxExpandedBytes);
        }
        catch (InvalidDataException)
        {
            result = UpdateFailure.NotABuild;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Log.Error("update", "event=extract-failed", ex);
            result = UpdateFailure.FolderNotWritable;
        }
        if (result is { } failure)
        {
            Log.Info("update", $"event=package-rejected reason={failure}");
            TryDeleteDirectory(staging);
        }
        return result;
    }

    private static UpdateFailure? ExtractCore(string zipPath, string staging, ReleaseVersion expected, int maxEntries, long maxExpandedBytes)
    {
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, recursive: true);
        }

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > maxEntries)
        {
            return UpdateFailure.NotABuild;
        }
        var stagingPrefix = staging + Path.DirectorySeparatorChar;
        var targets = new List<(ZipArchiveEntry Entry, string Path)>(archive.Entries.Count);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            if (name.Length == 0
                || name.Contains('\\', StringComparison.Ordinal)
                || name.Contains(':', StringComparison.Ordinal)
                || name.StartsWith('/'))
            {
                return UpdateFailure.NotABuild;
            }
            var target = Path.GetFullPath(Path.Combine(staging, name));
            if (!target.StartsWith(stagingPrefix, StringComparison.Ordinal))
            {
                return UpdateFailure.NotABuild;
            }
            names.Add(name);
            targets.Add((entry, target));
        }
        if (RequiredFiles.Any(required => !names.Contains(required)))
        {
            return UpdateFailure.NotABuild;
        }

        Directory.CreateDirectory(staging);
        var budget = maxExpandedBytes;
        var buffer = new byte[81920];
        foreach (var (entry, target) in targets)
        {
            if (entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? staging);
            using var source = entry.Open();
            using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            int read;
            while ((read = source.Read(buffer)) > 0)
            {
                budget -= read;
                if (budget < 0)
                {
                    return UpdateFailure.NotABuild;
                }
                file.Write(buffer, 0, read);
            }
        }

        return VersionMatches(Path.Combine(staging, VersionedAssembly), expected) ? null : UpdateFailure.NotABuild;
    }

    /// <summary>True while every required file is still in the staging folder (antivirus may quarantine one after extraction).</summary>
    public static bool HasRequiredFiles(string stagingDirectory) =>
        RequiredFiles.All(file => File.Exists(Path.Combine(stagingDirectory, file)));

    private static bool VersionMatches(string assemblyPath, ReleaseVersion expected)
    {
        try
        {
            var version = AssemblyName.GetAssemblyName(assemblyPath).Version;
            var matches = version is not null && ReleaseVersion.FromAssemblyVersion(version) == expected;
            if (!matches)
            {
                Log.Info("update", $"event=version-mismatch expected={expected} found={version?.ToString() ?? "none"}");
            }
            return matches;
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException)
        {
            return false;
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("update", "event=staging-cleanup-failed", ex);
        }
    }
}
