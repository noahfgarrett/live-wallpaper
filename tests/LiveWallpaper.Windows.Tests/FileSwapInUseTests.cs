using LiveWallpaper.Core.Updates;

namespace LiveWallpaper.Windows.Tests;

/// <summary>
/// Windows lets a running exe or loaded DLL be moved but not overwritten: its image is opened with FILE_SHARE_DELETE.
/// These tests hold a file open the same way (and without that share mode) to check the swap and its rollback on real NTFS.
/// </summary>
public sealed class FileSwapInUseTests : IDisposable
{
    private static readonly ReleaseVersion Old = new(0, 5, 0);
    private static readonly ReleaseVersion New = new(0, 5, 1);
    private readonly string _app = Path.Combine(Path.GetTempPath(), "lw-swap-" + Guid.NewGuid().ToString("N"));

    public FileSwapInUseTests()
    {
        Write("LiveWallpaper.exe", "old-exe");
        Write("LiveWallpaper.dll", "old-dll");
        Write(".update/new/LiveWallpaper.exe", "new-exe");
        Write(".update/new/LiveWallpaper.dll", "new-dll");
    }

    public void Dispose()
    {
        if (Directory.Exists(_app))
        {
            Directory.Delete(_app, recursive: true);
        }
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_app, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? _app);
        File.WriteAllText(path, text);
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(_app, relative));

    [Fact]
    public void Swap_MovesAFileHeldOpenWithShareDelete()
    {
        WindowsOnly.Require();
        var swap = new FileSwap(_app, retries: 2, retryDelay: TimeSpan.FromMilliseconds(10));
        SwapOutcome outcome;
        using (new FileStream(Path.Combine(_app, "LiveWallpaper.dll"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            outcome = swap.Swap(Old, New);
        }

        Assert.IsType<SwapOutcome.Installed>(outcome);
        Assert.Equal("new-dll", Read("LiveWallpaper.dll"));
        Assert.Equal("old-dll", Read(".update/backup/LiveWallpaper.dll"));
    }

    [Fact]
    public void Swap_FileHeldWithoutShareDelete_RollsBack()
    {
        WindowsOnly.Require();
        var swap = new FileSwap(_app, retries: 2, retryDelay: TimeSpan.FromMilliseconds(10));
        SwapOutcome outcome;
        using (new FileStream(Path.Combine(_app, "LiveWallpaper.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            outcome = swap.Swap(Old, New);
        }

        Assert.IsType<SwapOutcome.RolledBack>(outcome);
        Assert.Equal("old-exe", Read("LiveWallpaper.exe"));
        Assert.Equal("old-dll", Read("LiveWallpaper.dll"));
        Assert.False(Directory.Exists(swap.UpdateDirectory));
    }
}
