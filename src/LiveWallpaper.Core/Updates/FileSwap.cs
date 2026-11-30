using System.Text.Json;
using LiveWallpaper.Core.Diagnostics;

namespace LiveWallpaper.Core.Updates;

/// <summary>
/// Swaps a staged build into the app folder in place. Each replaced file is moved into <c>.update/backup</c> and the new file is
/// moved into its place; on Windows a running exe or loaded DLL can be moved (renamed) but not overwritten. A journal written
/// before the first move lets any later start finish or undo the swap, so a crash never leaves a half-updated folder.
/// </summary>
public sealed class FileSwap(string appDirectory, int retries = 5, TimeSpan? retryDelay = null, Action<string, string>? move = null)
{
    public const string UpdateFolderName = ".update";

    private readonly string _app = Path.GetFullPath(appDirectory);
    private readonly TimeSpan _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(200);
    private readonly Action<string, string> _move = move ?? ((source, destination) => File.Move(source, destination, overwrite: false));

    public string UpdateDirectory => Path.Combine(_app, UpdateFolderName);

    public string NewDirectory => Path.Combine(UpdateDirectory, "new");

    public string BackupDirectory => Path.Combine(UpdateDirectory, "backup");

    public string JournalPath => Path.Combine(UpdateDirectory, "swap.json");

    public bool HasJournal => File.Exists(JournalPath);

    /// <summary>Moves every file under <see cref="NewDirectory"/> into the app folder. Throws if a journal already exists.</summary>
    public SwapOutcome Swap(ReleaseVersion oldVersion, ReleaseVersion newVersion)
    {
        if (HasJournal)
        {
            throw new InvalidOperationException("An earlier update hasn't been finished or undone.");
        }
        if (Directory.Exists(BackupDirectory))
        {
            Directory.Delete(BackupDirectory, recursive: true);
        }
        var paths = Directory.GetFiles(NewDirectory, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(NewDirectory, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
        WriteJournal(new SwapJournal(oldVersion.ToString(), newVersion.ToString(), paths, SwapState.Swapping));
        Log.Info("update", $"event=swap-start from={oldVersion} to={newVersion} files={paths.Count}");

        foreach (var path in paths)
        {
            var app = AppFile(path);
            try
            {
                if (File.Exists(app))
                {
                    Move(app, BackupFile(path));
                }
                Move(NewFile(path), app);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("update", $"event=swap-move-failed path={path}", ex);
                return RollBack(paths) ? new SwapOutcome.RolledBack(path) : new SwapOutcome.RollbackFailed(path);
            }
        }

        WriteJournal(new SwapJournal(oldVersion.ToString(), newVersion.ToString(), paths, SwapState.Installed));
        Log.Info("update", "event=swap-installed");
        return new SwapOutcome.Installed();
    }

    /// <summary>Runs on every start, before the main window: finishes, undoes or cleans up whatever an earlier update left.</summary>
    public Recovery Recover(ReleaseVersion running)
    {
        if (!Directory.Exists(UpdateDirectory))
        {
            return new Recovery.Nothing();
        }
        if (!HasJournal)
        {
            DeleteUpdateDirectory("leftovers");
            return new Recovery.CleanedLeftovers();
        }
        if (ReadJournal() is not { } journal)
        {
            Log.Info("update", "event=journal-unreadable");
            return new Recovery.JournalUnreadable();
        }
        switch (journal.State)
        {
            case SwapState.Swapping:
                Log.Info("update", "event=recover-interrupted-swap");
                return RollBack(journal.Paths) ? new Recovery.RolledBack() : new Recovery.RollbackFailed();
            case SwapState.Installed when journal.NewVersion == running:
                return new Recovery.ReadyToFinish(journal.NewVersion);
            case SwapState.Installed:
                Log.Info("update", $"event=journal-mismatch journal={journal.NewVersion} running={running}");
                DeleteUpdateDirectory("mismatch");
                return new Recovery.CleanedMismatch();
            default:
                return new Recovery.JournalUnreadable();
        }
    }

    /// <summary>Deletes the backup and journal once the new build is known to run. False if the folder couldn't be deleted.</summary>
    public bool Finish() => DeleteUpdateDirectory("finished");

    /// <summary>
    /// Undoes the swap of <paramref name="paths"/> using only what is on disk, so it works after a crash too. For each path, a
    /// staged file still in <c>new</c> means its new file never moved in; otherwise the new file is moved back to <c>new</c>.
    /// Then any backed-up original is moved back. True when the folder is restored and the update folder removed.
    /// </summary>
    private bool RollBack(IReadOnlyList<string> paths)
    {
        try
        {
            for (var i = paths.Count - 1; i >= 0; i--)
            {
                var path = paths[i];
                var app = AppFile(path);
                var staged = NewFile(path);
                var backup = BackupFile(path);
                if (!File.Exists(staged) && File.Exists(app))
                {
                    Move(app, staged);
                }
                if (File.Exists(backup))
                {
                    Move(backup, app);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("update", "event=rollback-failed", ex);
            return false;
        }
        Log.Info("update", "event=rolled-back");
        DeleteUpdateDirectory("rolled-back");
        return true;
    }

    private void Move(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? _app);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                _move(source, destination);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < retries)
            {
                Thread.Sleep(_retryDelay);
            }
        }
    }

    private string AppFile(string path) => Path.Combine(_app, path);

    private string NewFile(string path) => Path.Combine(NewDirectory, path);

    private string BackupFile(string path) => Path.Combine(BackupDirectory, path);

    private void WriteJournal(SwapJournal journal)
    {
        Directory.CreateDirectory(UpdateDirectory);
        var temp = JournalPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(journal, SwapJournalJsonContext.Default.SwapJournal));
        AtomicFile.Replace(temp, JournalPath);
    }

    /// <summary>The journal with its versions parsed and every path checked to stay inside the app folder, or null.</summary>
    private ValidJournal? ReadJournal()
    {
        SwapJournal? journal;
        try
        {
            journal = JsonSerializer.Deserialize(File.ReadAllText(JournalPath), SwapJournalJsonContext.Default.SwapJournal);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        if (journal?.Paths is not { } rawPaths
            || !ReleaseVersion.TryParseTag("v" + journal.NewVersion, out var newVersion)
            || !ReleaseVersion.TryParseTag("v" + journal.OldVersion, out _)
            || !Enum.IsDefined(journal.State)
            || rawPaths.Count > UpdatePackage.MaxEntries)
        {
            return null;
        }
        var paths = new List<string>(rawPaths.Count);
        var appPrefix = _app + Path.DirectorySeparatorChar;
        foreach (var path in rawPaths)
        {
            if (string.IsNullOrEmpty(path)
                || path.Contains('\\', StringComparison.Ordinal)
                || path.Contains(':', StringComparison.Ordinal)
                || Path.IsPathRooted(path)
                || path.Split('/').Any(segment => segment is "" or "." or "..")
                || !Path.GetFullPath(Path.Combine(_app, path)).StartsWith(appPrefix, StringComparison.Ordinal))
            {
                return null;
            }
            paths.Add(path);
        }
        return new ValidJournal(newVersion, paths, journal.State);
    }

    private bool DeleteUpdateDirectory(string reason)
    {
        try
        {
            if (Directory.Exists(UpdateDirectory))
            {
                Directory.Delete(UpdateDirectory, recursive: true);
            }
            Log.Info("update", $"event=update-folder-deleted reason={reason}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("update", $"event=update-folder-delete-failed reason={reason}", ex);
            return false;
        }
    }

    private sealed record ValidJournal(ReleaseVersion NewVersion, IReadOnlyList<string> Paths, SwapState State);
}
