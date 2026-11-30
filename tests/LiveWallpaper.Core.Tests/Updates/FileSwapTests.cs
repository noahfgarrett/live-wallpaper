using System.Text.Json;
using LiveWallpaper.Core.Updates;

namespace LiveWallpaper.Core.Tests.Updates;

public sealed class FileSwapTests : IDisposable
{
    private static readonly ReleaseVersion Old = new(0, 5, 0);
    private static readonly ReleaseVersion New = new(0, 5, 1);
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(1);
    private readonly TempDirectory _dir = new();

    public FileSwapTests()
    {
        Write("LiveWallpaper.exe", "old-exe");
        Write("LiveWallpaper.dll", "old-dll");
        Write("keep.txt", "mine");
        Write(".update/new/LiveWallpaper.exe", "new-exe");
        Write(".update/new/LiveWallpaper.dll", "new-dll");
        Write(".update/new/sub/new.dll", "new-sub");
    }

    public void Dispose() => _dir.Dispose();

    private string App => _dir.Path;

    private void Write(string relative, string text)
    {
        var path = Path.Combine(App, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? App);
        File.WriteAllText(path, text);
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(App, relative));

    private bool Exists(string relative) => File.Exists(Path.Combine(App, relative));

    /// <summary>Every file outside .update, with its content: what the user would see in the folder.</summary>
    private Dictionary<string, string> AppFiles() =>
        Directory.GetFiles(App, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(App, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith(".update/", StringComparison.Ordinal))
            .ToDictionary(f => f, Read);

    private FileSwap Swapper(Action<string, string>? move = null) => new(App, retries: 3, retryDelay: Fast, move: move);

    private static void DefaultMove(string source, string destination) => File.Move(source, destination, overwrite: false);

    /// <summary>A mover that fails (every retry) for the move it sees at call <paramref name="failAt"/>, and for any later repeat of that same move.</summary>
    private static Action<string, string> FailingAt(int failAt, Func<Exception>? error = null)
    {
        var calls = 0;
        (string, string)? poisoned = null;
        return (source, destination) =>
        {
            if (poisoned is null && calls == failAt)
            {
                poisoned = (source, destination);
            }
            if (poisoned == (source, destination))
            {
                throw error?.Invoke() ?? new IOException("in use");
            }
            calls++;
            DefaultMove(source, destination);
        };
    }

    private SwapJournal ReadJournal(FileSwap swap)
    {
        var journal = JsonSerializer.Deserialize(File.ReadAllText(swap.JournalPath), SwapJournalJsonContext.Default.SwapJournal);
        Assert.NotNull(journal);
        return journal;
    }

    [Fact]
    public void Swap_InstallsNewFilesAndBacksUpReplacedOnes()
    {
        var swap = Swapper();

        var outcome = swap.Swap(Old, New);

        Assert.IsType<SwapOutcome.Installed>(outcome);
        Assert.Equal("new-exe", Read("LiveWallpaper.exe"));
        Assert.Equal("new-dll", Read("LiveWallpaper.dll"));
        Assert.Equal("new-sub", Read("sub/new.dll"));
        Assert.Equal("mine", Read("keep.txt"));
        Assert.Equal("old-exe", Read(".update/backup/LiveWallpaper.exe"));
        Assert.Equal("old-dll", Read(".update/backup/LiveWallpaper.dll"));
        var journal = ReadJournal(swap);
        Assert.Equal(SwapState.Installed, journal.State);
        Assert.Equal(["LiveWallpaper.dll", "LiveWallpaper.exe", "sub/new.dll"], journal.Paths);
        Assert.Equal("0.5.0", journal.OldVersion);
        Assert.Equal("0.5.1", journal.NewVersion);
    }

    [Fact]
    public void Swap_WritesJournalBeforeFirstMove()
    {
        SwapState? stateAtFirstMove = null;
        FileSwap? swap = null;
        swap = Swapper((source, destination) =>
        {
            stateAtFirstMove ??= ReadJournal(swap!).State; // swap is assigned before Swap runs.
            DefaultMove(source, destination);
        });

        swap.Swap(Old, New);

        Assert.Equal(SwapState.Swapping, stateAtFirstMove);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Swap_FailureAtAnyMove_RestoresOriginalFolder(int failAt)
    {
        var before = AppFiles();
        var swap = Swapper(FailingAt(failAt));

        var outcome = swap.Swap(Old, New);

        Assert.IsType<SwapOutcome.RolledBack>(outcome);
        Assert.Equal(before, AppFiles());
        Assert.False(Directory.Exists(swap.UpdateDirectory));
    }

    [Fact]
    public void Swap_RetriesTransientFailures()
    {
        var failures = 0;
        var swap = Swapper((source, destination) =>
        {
            if (failures < 2)
            {
                failures++;
                throw new IOException("busy");
            }
            DefaultMove(source, destination);
        });

        Assert.IsType<SwapOutcome.Installed>(swap.Swap(Old, New));
    }

    [Fact]
    public void Swap_RefusesWhileAJournalExists()
    {
        var swap = Swapper();
        Write(".update/swap.json", "{}");

        Assert.Throws<InvalidOperationException>(() => swap.Swap(Old, New));
        Assert.Equal("old-exe", Read("LiveWallpaper.exe"));
    }

    [Fact]
    public void Swap_FailedRollback_KeepsJournalAndBackup()
    {
        // Forward: dll→backup (0), new dll→app (1), exe→backup (2, fails). Rollback then tries app dll→new, which also fails.
        var swap = Swapper((source, destination) =>
        {
            if (source.EndsWith("LiveWallpaper.exe", StringComparison.Ordinal) && destination.Contains("backup", StringComparison.Ordinal))
            {
                throw new IOException("exe in use");
            }
            if (destination.EndsWith(Path.Combine("new", "LiveWallpaper.dll"), StringComparison.Ordinal))
            {
                throw new IOException("dll in use");
            }
            DefaultMove(source, destination);
        });

        var outcome = swap.Swap(Old, New);

        Assert.IsType<SwapOutcome.RollbackFailed>(outcome);
        Assert.True(swap.HasJournal);
        Assert.Equal(SwapState.Swapping, ReadJournal(swap).State);
        Assert.Equal("old-dll", Read(".update/backup/LiveWallpaper.dll"));
    }

    [Fact]
    public void Recover_NoUpdateFolder_DoesNothing()
    {
        Directory.Delete(Path.Combine(App, ".update"), recursive: true);

        Assert.IsType<Recovery.Nothing>(Swapper().Recover(Old));
    }

    [Fact]
    public void Recover_LeftoversWithoutJournal_AreDeleted()
    {
        var swap = Swapper();

        Assert.IsType<Recovery.CleanedLeftovers>(swap.Recover(Old));
        Assert.False(Directory.Exists(swap.UpdateDirectory));
        Assert.Equal("old-exe", Read("LiveWallpaper.exe"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Recover_Swapping_RollsBack(int crashAt)
    {
        var before = AppFiles();
        var crashing = Swapper(FailingAt(crashAt, () => new InvalidOperationException("power cut")));
        Assert.Throws<InvalidOperationException>(() => crashing.Swap(Old, New));

        var recovery = Swapper().Recover(New);

        Assert.IsType<Recovery.RolledBack>(recovery);
        Assert.Equal(before, AppFiles());
        Assert.False(Directory.Exists(crashing.UpdateDirectory));
    }

    [Fact]
    public void Recover_Swapping_RollbackFailsAgain()
    {
        var crashing = Swapper(FailingAt(2, () => new InvalidOperationException("power cut")));
        Assert.Throws<InvalidOperationException>(() => crashing.Swap(Old, New));

        var recovery = Swapper((_, _) => throw new IOException("still in use")).Recover(New);

        Assert.IsType<Recovery.RollbackFailed>(recovery);
        Assert.True(crashing.HasJournal);
        Assert.True(Exists(".update/backup/LiveWallpaper.dll"));
    }

    [Fact]
    public void Recover_InstalledMatchingVersion_IsReadyToFinish()
    {
        var swap = Swapper();
        swap.Swap(Old, New);

        var recovery = Assert.IsType<Recovery.ReadyToFinish>(swap.Recover(New));

        Assert.Equal(New, recovery.NewVersion);
        Assert.True(Exists(".update/backup/LiveWallpaper.exe"));
    }

    [Fact]
    public void Recover_InstalledOtherVersion_CleansUp()
    {
        var swap = Swapper();
        swap.Swap(Old, New);

        Assert.IsType<Recovery.CleanedMismatch>(swap.Recover(Old));
        Assert.False(Directory.Exists(swap.UpdateDirectory));
        Assert.Equal("new-exe", Read("LiveWallpaper.exe"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"oldVersion":"0.5.0","newVersion":"0.5.1","paths":["../x"],"replaced":[],"state":"Swapping"}""")]
    [InlineData("""{"oldVersion":"0.5.0","newVersion":"0.5.1","paths":["a\\b"],"replaced":[],"state":"Swapping"}""")]
    [InlineData("""{"oldVersion":"0.5.0","newVersion":"0.5.1","paths":[""],"replaced":[],"state":"Swapping"}""")]
    [InlineData("""{"oldVersion":"0.5.0","newVersion":"banana","paths":["a"],"replaced":[],"state":"Installed"}""")]
    [InlineData("""{"paths":["a"]}""")]
    [InlineData("""{"oldVersion":"0.5.0","newVersion":"0.5.1","paths":["a"],"replaced":["b"],"state":"Swapping"}""")]
    [InlineData("""{"oldVersion":"0.5.0","newVersion":"0.5.1","paths":["a"],"state":"Swapping"}""")]
    [InlineData("rooted")]
    public void Recover_BadJournal_TouchesNothing(string journal)
    {
        var swap = Swapper();
        var text = journal == "rooted"
            ? $$"""{"oldVersion":"0.5.0","newVersion":"0.5.1","paths":[{{JsonSerializer.Serialize(Path.Combine(App, "LiveWallpaper.exe"))}}],"replaced":[],"state":"Swapping"}"""
            : journal;
        Write(".update/swap.json", text);
        var before = AppFiles();

        Assert.IsType<Recovery.JournalUnreadable>(swap.Recover(New));
        Assert.Equal(before, AppFiles());
        Assert.Equal(text, Read(".update/swap.json"));
        Assert.True(Exists(".update/new/LiveWallpaper.exe"));
    }

    [Fact]
    public void HasJournal_TrueOnlyWhileJournalExists()
    {
        var swap = Swapper();
        Assert.False(swap.HasJournal);

        swap.Swap(Old, New);
        Assert.True(swap.HasJournal);

        swap.Finish();
        Assert.False(swap.HasJournal);
    }

    [Fact]
    public void Recover_AppDirectoryWithTrailingSeparator_IsReadyToFinish()
    {
        // AppContext.BaseDirectory, which the app passes, ends with a separator.
        var swap = new FileSwap(App + Path.DirectorySeparatorChar, retries: 3, retryDelay: Fast);
        swap.Swap(Old, New);

        Assert.IsType<Recovery.ReadyToFinish>(swap.Recover(New));
    }

    [Fact]
    public void Recover_AppDirectoryWithTrailingSeparator_RollsBackInterruptedSwap()
    {
        var before = AppFiles();
        var crashing = new FileSwap(App + Path.DirectorySeparatorChar, retries: 3, retryDelay: Fast,
            move: FailingAt(2, () => new InvalidOperationException("power cut")));
        Assert.Throws<InvalidOperationException>(() => crashing.Swap(Old, New));

        var recovery = new FileSwap(App + Path.DirectorySeparatorChar, retries: 3, retryDelay: Fast).Recover(New);

        Assert.IsType<Recovery.RolledBack>(recovery);
        Assert.Equal(before, AppFiles());
    }

    [Fact]
    public void Swap_RollBack_LeavesUntouchedOriginalAlone_WhenItsStagedCopyVanished()
    {
        // Antivirus quarantines a staged file while the swap runs: a later path's original must survive the rollback.
        Write("zz.dll", "old-zz");
        Write(".update/new/zz.dll", "new-zz");
        var before = AppFiles();
        var swap = Swapper((source, destination) =>
        {
            if (source.EndsWith("LiveWallpaper.exe", StringComparison.Ordinal) && destination.Contains("backup", StringComparison.Ordinal))
            {
                File.Delete(Path.Combine(App, ".update", "new", "zz.dll"));
                throw new IOException("exe in use");
            }
            DefaultMove(source, destination);
        });

        Assert.IsType<SwapOutcome.RolledBack>(swap.Swap(Old, New));
        Assert.Equal(before, AppFiles());
    }

    [Fact]
    public void Recover_Swapping_LeavesUntouchedOriginalAlone_WhenItsStagedCopyVanished()
    {
        Write("zz.dll", "old-zz");
        Write(".update/new/zz.dll", "new-zz");
        var before = AppFiles();
        var crashing = Swapper(FailingAt(1, () => new InvalidOperationException("power cut")));
        Assert.Throws<InvalidOperationException>(() => crashing.Swap(Old, New));
        File.Delete(Path.Combine(App, ".update", "new", "zz.dll"));

        Assert.IsType<Recovery.RolledBack>(Swapper().Recover(New));
        Assert.Equal(before, AppFiles());
    }

    [Fact]
    public void Finish_DeletesUpdateFolder()
    {
        var swap = Swapper();
        swap.Swap(Old, New);

        Assert.True(swap.Finish());
        Assert.False(Directory.Exists(swap.UpdateDirectory));
        Assert.Equal("new-exe", Read("LiveWallpaper.exe"));
    }
}
