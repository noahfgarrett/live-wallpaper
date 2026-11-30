using System.Text.Json.Serialization;

namespace LiveWallpaper.Core.Updates;

public enum SwapState
{
    /// <summary>Files are being moved; any later start must roll back.</summary>
    Swapping,

    /// <summary>Every file is in place; the backup is kept until the new build's engine answers.</summary>
    Installed,
}

/// <summary>
/// The on-disk record of an in-place update, written before the first file moves. <see cref="Paths"/> are relative,
/// forward-slash paths of the files the update replaces or adds; <see cref="Replaced"/> are the ones that had an original
/// in the app folder, so a rollback knows which app files it may move out. Strings are nullable because the file is outside data.
/// </summary>
public sealed record SwapJournal(
    string? OldVersion,
    string? NewVersion,
    IReadOnlyList<string?>? Paths,
    IReadOnlyList<string?>? Replaced,
    SwapState State);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(SwapJournal))]
public sealed partial class SwapJournalJsonContext : JsonSerializerContext;

/// <summary>The result of <see cref="FileSwap.Swap"/>.</summary>
public abstract record SwapOutcome
{
    private SwapOutcome()
    {
    }

    public sealed record Installed : SwapOutcome;

    /// <summary>A move failed and every move was undone; <paramref name="Path"/> is the file that couldn't be moved.</summary>
    public sealed record RolledBack(string Path) : SwapOutcome;

    /// <summary>A move failed and undoing it failed too; the journal and backup are kept for the next start.</summary>
    public sealed record RollbackFailed(string Path) : SwapOutcome;
}

/// <summary>What <see cref="FileSwap.Recover"/> found and did on start.</summary>
public abstract record Recovery
{
    private Recovery()
    {
    }

    public sealed record Nothing : Recovery;

    public sealed record CleanedLeftovers : Recovery;

    /// <summary>An interrupted swap was undone: the folder holds the previous build again, so the app should restart.</summary>
    public sealed record RolledBack : Recovery;

    public sealed record RollbackFailed : Recovery;

    /// <summary>The running build is the one the journal installed; call <see cref="FileSwap.Finish"/> once its engine answers.</summary>
    public sealed record ReadyToFinish(ReleaseVersion NewVersion) : Recovery;

    public sealed record CleanedMismatch : Recovery;

    public sealed record JournalUnreadable : Recovery;
}
