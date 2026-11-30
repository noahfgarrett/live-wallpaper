using System.IO.Compression;
using LiveWallpaper.Core.Updates;

namespace LiveWallpaper.Core.Tests.Updates;

public sealed class UpdatePackageTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose()
    {
        // A test may leave a folder read-only; make it writable again so cleanup succeeds.
        if (!OperatingSystem.IsWindows())
        {
            foreach (var directory in Directory.GetDirectories(_dir.Path, "*", SearchOption.AllDirectories).Append(_dir.Path))
            {
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        _dir.Dispose();
    }

    private static readonly byte[] TestAssembly = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "LiveWallpaper.Core.dll"));

    // LiveWallpaper.Core.dll stands in for LiveWallpaper.dll; it is built with the solution's <Version>, so it always has one.
    private static readonly ReleaseVersion BuiltVersion =
        ReleaseVersion.FromAssemblyVersion(typeof(ReleaseVersion).Assembly.GetName().Version ?? new Version(0, 0, 0));

    private string Staging => Path.Combine(_dir.Path, "app", ".update", "new");

    private static Dictionary<string, byte[]> GoodEntries() => new()
    {
        ["LiveWallpaper.exe"] = [1, 2, 3],
        ["LiveWallpaper.Engine.exe"] = [4, 5, 6],
        ["LiveWallpaper.dll"] = TestAssembly,
        ["runtimes/win-x64/native/a.dll"] = [7, 8],
    };

    private string Zip(IReadOnlyDictionary<string, byte[]> entries)
    {
        var path = Path.Combine(_dir.Path, "download-" + Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, bytes) in entries)
        {
            using var stream = archive.CreateEntry(name).Open();
            stream.Write(bytes);
        }
        return path;
    }

    [Fact]
    public void Extract_GoodZip_WritesAllFilesUnderStaging()
    {
        var result = UpdatePackage.Extract(Zip(GoodEntries()), Staging, BuiltVersion);

        Assert.Null(result);
        foreach (var (name, bytes) in GoodEntries())
        {
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(Staging, name)));
        }
    }

    [Fact]
    public void Extract_SkipsDirectoryEntries()
    {
        var entries = GoodEntries();
        entries["runtimes/"] = [];

        Assert.Null(UpdatePackage.Extract(Zip(entries), Staging, BuiltVersion));
        Assert.True(Directory.Exists(Path.Combine(Staging, "runtimes")));
    }

    [Fact]
    public void Extract_ReplacesStaleStagingFolder()
    {
        Directory.CreateDirectory(Staging);
        File.WriteAllText(Path.Combine(Staging, "old.txt"), "stale");

        Assert.Null(UpdatePackage.Extract(Zip(GoodEntries()), Staging, BuiltVersion));
        Assert.False(File.Exists(Path.Combine(Staging, "old.txt")));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("/abs.txt")]
    [InlineData("C:/abs.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("a\\..\\..\\evil.txt")]
    public void Extract_RejectsPathsOutsideStaging(string entry)
    {
        var entries = GoodEntries();
        entries[entry] = [9];

        var result = UpdatePackage.Extract(Zip(entries), Staging, BuiltVersion);

        Assert.Equal(UpdateFailure.NotABuild, result);
        Assert.False(Directory.Exists(Staging));
        Assert.False(File.Exists(Path.Combine(_dir.Path, "app", ".update", "evil.txt")));
        Assert.False(File.Exists(Path.Combine(_dir.Path, "evil.txt")));
    }

    [Theory]
    [InlineData("LiveWallpaper.exe")]
    [InlineData("LiveWallpaper.dll")]
    [InlineData("LiveWallpaper.Engine.exe")]
    public void Extract_RejectsMissingRequiredFile(string missing)
    {
        var entries = GoodEntries();
        entries.Remove(missing);

        Assert.Equal(UpdateFailure.NotABuild, UpdatePackage.Extract(Zip(entries), Staging, BuiltVersion));
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public void Extract_RejectsZipOfTheFolder()
    {
        var nested = GoodEntries().ToDictionary(e => "LiveWallpaper-win-x64/" + e.Key, e => e.Value);

        Assert.Equal(UpdateFailure.NotABuild, UpdatePackage.Extract(Zip(nested), Staging, BuiltVersion));
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public void Extract_RejectsVersionMismatch()
    {
        var other = BuiltVersion with { Patch = BuiltVersion.Patch + 1 };

        Assert.Equal(UpdateFailure.NotABuild, UpdatePackage.Extract(Zip(GoodEntries()), Staging, other));
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public void Extract_RejectsDllThatIsNotAnAssembly()
    {
        var entries = GoodEntries();
        entries["LiveWallpaper.dll"] = [0x4D, 0x5A, 1, 2, 3];

        Assert.Equal(UpdateFailure.NotABuild, UpdatePackage.Extract(Zip(entries), Staging, BuiltVersion));
    }

    [Fact]
    public void Extract_RejectsTooManyEntries()
    {
        Assert.Equal(UpdateFailure.NotABuild, UpdatePackage.Extract(Zip(GoodEntries()), Staging, BuiltVersion, maxEntries: 3));
    }

    [Fact]
    public void Extract_RejectsTooLargeExpansion()
    {
        Assert.Equal(UpdateFailure.NotABuild, UpdatePackage.Extract(Zip(GoodEntries()), Staging, BuiltVersion, maxExpandedBytes: 10));
        Assert.False(Directory.Exists(Staging));
    }

    [Fact]
    public void Extract_RejectsCorruptZip()
    {
        var path = Path.Combine(_dir.Path, "junk.zip");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6, 7, 8, 9]);

        Assert.Equal(UpdateFailure.NotABuild, UpdatePackage.Extract(path, Staging, BuiltVersion));
    }

    [Fact]
    public void Extract_ReportsUnwritableStaging()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses Unix permissions to make the folder read-only.");
        var app = Path.Combine(_dir.Path, "app");
        Directory.CreateDirectory(app);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(app, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
        Assert.SkipWhen(Environment.UserName == "root", "Root ignores folder permissions.");

        Assert.Equal(UpdateFailure.FolderNotWritable, UpdatePackage.Extract(Zip(GoodEntries()), Staging, BuiltVersion));
    }

    [Fact]
    public void Extract_StagingWithTrailingSeparator_Works()
    {
        Assert.Null(UpdatePackage.Extract(Zip(GoodEntries()), Staging + Path.DirectorySeparatorChar, BuiltVersion));
        Assert.True(File.Exists(Path.Combine(Staging, "LiveWallpaper.exe")));
    }

    [Fact]
    public void HasRequiredFiles_TrueAfterExtract_FalseWhenOneVanishes()
    {
        UpdatePackage.Extract(Zip(GoodEntries()), Staging, BuiltVersion);
        Assert.True(UpdatePackage.HasRequiredFiles(Staging));

        File.Delete(Path.Combine(Staging, "LiveWallpaper.Engine.exe"));

        Assert.False(UpdatePackage.HasRequiredFiles(Staging));
    }
}
