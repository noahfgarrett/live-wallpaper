namespace LiveWallpaper.Core.Updates;

/// <summary>Why a check or an update didn't go ahead. Every value has user-facing copy in <see cref="UpdateMessages"/>.</summary>
public enum UpdateFailure
{
    Offline,
    RateLimited,
    BadResponse,
    Mismatch,
    NotABuild,
    FolderNotWritable,
    FileInUse,
    RollbackFailed,
    PendingSwap,
    JournalUnreadable,
}

public static class UpdateMessages
{
    /// <summary>The message Settings shows for <paramref name="failure"/>; <paramref name="appDirectory"/> is the app's own folder.</summary>
    public static string Describe(UpdateFailure failure, string appDirectory) => failure switch
    {
        UpdateFailure.Offline => "Couldn't reach GitHub. Check your connection and try again.",
        UpdateFailure.RateLimited => "GitHub is limiting update checks right now. Try again in an hour.",
        UpdateFailure.BadResponse => "GitHub sent an answer Live Wallpaper didn't understand. Try again later.",
        UpdateFailure.Mismatch => "The download didn't match the release. Nothing was changed.",
        UpdateFailure.NotABuild => "That release's zip isn't a Live Wallpaper build. Nothing was changed.",
        UpdateFailure.FolderNotWritable => $"Live Wallpaper can't write to its folder ({appDirectory}). Move the folder somewhere you own, like Documents, and try again.",
        UpdateFailure.FileInUse => "A file was in use, so the update was undone. Close anything using the Live Wallpaper folder and try again.",
        UpdateFailure.RollbackFailed or UpdateFailure.JournalUnreadable =>
            $"The update couldn't be undone. Your previous files are in {Path.Combine(appDirectory, ".update", "backup")}.",
        UpdateFailure.PendingSwap => "Finish or undo the last update first: reopen Live Wallpaper.",
        _ => throw new ArgumentOutOfRangeException(nameof(failure), failure, "Unknown update failure."),
    };
}
