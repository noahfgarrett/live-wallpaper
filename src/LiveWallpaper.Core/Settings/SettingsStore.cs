using System.Globalization;
using System.Text.Json;
using LiveWallpaper.Core.Models;

namespace LiveWallpaper.Core.Settings;

public enum SettingsLoadOutcome
{
    Loaded,
    Missing,
    CorruptReplaced,
}

public sealed record SettingsLoadResult(AppSettings Settings, SettingsLoadOutcome Outcome, string? BackupPath);

public sealed class SettingsStore(string filePath, TimeProvider timeProvider)
{
    public SettingsLoadResult Load()
    {
        if (!File.Exists(filePath))
        {
            return new SettingsLoadResult(new AppSettings(), SettingsLoadOutcome.Missing, null);
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var settings = JsonSerializer.Deserialize(stream, CoreJsonContext.Default.AppSettings)
                ?? throw new JsonException("Settings file contained null.");
            Validate(settings);
            return new SettingsLoadResult(settings, SettingsLoadOutcome.Loaded, null);
        }
        catch (JsonException)
        {
            var stamp = timeProvider.GetUtcNow().UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            var backupPath = $"{filePath}.corrupt-{stamp}";
            File.Move(filePath, backupPath, overwrite: true);
            var defaults = new AppSettings();
            Save(defaults);
            return new SettingsLoadResult(defaults, SettingsLoadOutcome.CorruptReplaced, backupPath);
        }
    }

    /// <summary>
    /// The saved settings, or the defaults when the file is missing, unreadable or invalid. Never moves, renames or writes
    /// anything: the engine is the only writer, and this is for the app when the engine isn't running.
    /// </summary>
    public AppSettings ReadOnly()
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var settings = JsonSerializer.Deserialize(stream, CoreJsonContext.Default.AppSettings);
            if (settings is null)
            {
                return new AppSettings();
            }
            Validate(settings);
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    private static void Validate(AppSettings settings)
    {
        if (settings.SchemaVersion != AppSettings.CurrentSchemaVersion
            || !Enum.IsDefined(settings.FrameRate)
            || !Enum.IsDefined(settings.DefaultScaling))
        {
            throw new JsonException("Unsupported settings version or value.");
        }
        foreach (var assignment in settings.Monitors)
        {
            if (assignment is null
                || string.IsNullOrWhiteSpace(assignment.MonitorId)
                || assignment.LibraryItemId == Guid.Empty
                || !Enum.IsDefined(assignment.Scaling))
            {
                throw new JsonException("Settings file contains an invalid monitor assignment.");
            }
        }
    }

    public void Save(AppSettings settings)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = filePath + ".tmp";
        using (var stream = File.Create(tempPath))
        {
            JsonSerializer.Serialize(stream, settings, CoreJsonContext.Default.AppSettings);
        }
        AtomicFile.Replace(tempPath, filePath);
    }
}
