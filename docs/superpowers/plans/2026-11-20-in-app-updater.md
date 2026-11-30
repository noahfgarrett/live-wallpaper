# In-app Updater Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let Live Wallpaper replace itself, in its own folder, with a newer GitHub release, from a button in Settings.

**Architecture:** Portable logic lives in `LiveWallpaper.Core/Updates/` and is unit-tested on the Mac: version parsing, release selection, the GitHub HTTP client (behind an injectable `HttpMessageHandler`), zip validation and extraction, and the journaled file swap. The WPF app only orchestrates: it stops the engine, runs the swap, starts the new exe with `--finish-update <pid>`, recovers on start, and shows the Settings UI.

**Tech Stack:** C# / .NET 10, WPF + WPF-UI, xunit.v3. BCL only: `HttpClient`, `System.Text.Json` source generation, `System.IO.Compression`, `System.Security.Cryptography`.

**Spec:** `docs/superpowers/specs/2026-11-20-in-app-updater-design.md` (binding; section numbers below refer to it).

## Global Constraints

- No new NuGet packages. Package versions live in `Directory.Packages.props`; none change.
- TreatWarningsAsErrors is on. CI must stay at 0 warnings. No `!` null-forgiving without a comment giving the reason. No `any`-style `object` plumbing; use records and discriminated unions with exhaustive `switch` (`_ => throw new UnreachableException()` only where the compiler can't prove exhaustiveness).
- Releases API: `https://api.github.com/repos/noahfgarrett/live-wallpaper/releases?per_page=30`, headers `User-Agent: LiveWallpaper/<version>` and `Accept: application/vnd.github+json`.
- Asset name pattern: `LiveWallpaper-win-x64-*.zip`; digest format `sha256:<64 hex>`.
- Limits: download ≤ 1 GB and equal to the API `size`; zip ≤ 2,000 entries and ≤ 2 GB expanded; API timeout 15 s; download stall timeout 30 s; move retries 5 × 200 ms; engine exit wait 5 s; old-app exit wait 15 s.
- Required files at the zip root: `LiveWallpaper.exe`, `LiveWallpaper.dll`, `LiveWallpaper.Engine.exe`.
- Folders: `<app>\.update\new\`, `<app>\.update\backup\`, journal `<app>\.update\swap.json`; download to `%LOCALAPPDATA%\LiveWallpaper\updates\download.zip`.
- `AppSettings.CurrentSchemaVersion` stays 2. `EngineProtocol.Current` becomes 2.
- User-facing copy is exactly as in spec §5.3 and §5.8. Logs use `Log.Info("update", "event=… key=value")`.
- Run tests on the Mac with `PATH="$HOME/.dotnet:$PATH" dotnet test -c Release` (Windows-only tests skip there and run on CI).
- Conventional commits on `feat/in-app-updater`, each ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **A truncated download** (the connection drops but the stream ends "cleanly"): the length check rejects it, and no partial `download.zip` is left. Test in Task 3.
2. **A zip of the folder instead of its contents** (everything under `LiveWallpaper-win-x64/`): rejected as not a Live Wallpaper build, not extracted halfway. Test in Task 4.
3. **An app folder that can't be written** (Program Files, or a read-only folder): reported as `FolderNotWritable` before the engine is stopped. Test in Task 4.
4. **A corrupt or tampered journal** (unparseable, or a path containing `..` or rooted): recovery touches nothing and reports `JournalUnreadable`, and a new update refuses to start. Test in Task 5.
5. **GitHub answers 200 with junk** (HTML, an empty body, an object instead of an array): `CheckFailed(BadResponse)`, no exception reaches the UI. Test in Task 3.

---

### Task 1: Version number and release versions

**Files:**
- Modify: `Directory.Build.props` (add `<Version>0.5.0</Version>` to the first `PropertyGroup`)
- Create: `src/LiveWallpaper.Core/Updates/ReleaseVersion.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Updates/ReleaseVersionTests.cs`

**Interfaces:**
- Produces:
  - `public readonly record struct ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>` with `ToString()` → `"0.5.0"` and the comparison operators `<`, `>`, `<=`, `>=`.
  - `public static bool TryParseTag(string? tag, out ReleaseVersion version)`: accepts `^v(\d+)\.(\d+)\.(\d+)(-[0-9A-Za-z.-]+)?$`; components must fit in `int`.
  - `public static ReleaseVersion FromAssemblyVersion(Version version)` → (Major, Minor, Build); a `Build` of -1 becomes 0.
  - `public static string Describe(string? informationalVersion)`: `"0.5.0+abcdef1234…"` → `"0.5.0 (abcdef1)"`, `"0.5.0"` → `"0.5.0"`, null or empty → `"unknown"`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("v0.5.0", 0, 5, 0)]
[InlineData("v0.4.0-m5", 0, 4, 0)]
[InlineData("v1.12.3-test.2", 1, 12, 3)]
public void TryParseTag_AcceptsTagsWithOptionalLabel(string tag, int major, int minor, int patch)
// Assert.True(...); Assert.Equal(new ReleaseVersion(major, minor, patch), v)

[Theory]
[InlineData(null)] [InlineData("")] [InlineData("0.5.0")] [InlineData("v0.5")] [InlineData("v0.5.0.1")]
[InlineData("v0.5.0-")] [InlineData("v99999999999.0.0")] [InlineData(" v0.5.0")] [InlineData("v0.5.0-m 5")]
public void TryParseTag_RejectsAnythingElse(string? tag)

[Fact] public void Compare_IgnoresLabels() // v0.4.0-m9 parses equal to v0.4.0-m10
[Fact] public void Compare_OrdersNumerically() // 0.10.0 > 0.9.9; 0.3.1 > 0.3.0; 1.0.0 > 0.99.99
[Fact] public void FromAssemblyVersion_UsesMajorMinorBuild() // new Version(0,5,0,0) -> 0.5.0; new Version(2,1) -> 2.1.0
[Theory]
[InlineData("0.5.0+a1b2c3d4e5f6", "0.5.0 (a1b2c3d)")]
[InlineData("0.5.0", "0.5.0")]
[InlineData(null, "unknown")]
public void Describe_ShowsVersionAndShortCommit(string? informational, string expected)
[Fact] public void BuiltAssemblies_CarryTheProjectVersion() // typeof(ReleaseVersion).Assembly.GetName().Version major/minor/build == 0.5.0
```

- [ ] **Step 2: Run the tests and see them fail** — `dotnet test -c Release --filter-class "*ReleaseVersionTests"`; expected: compile errors (type missing).
- [ ] **Step 3: Implement `ReleaseVersion` and add `<Version>0.5.0</Version>`.** Use a `[GeneratedRegex]` for the tag. `Describe` takes the text after `+`, first 7 characters.
- [ ] **Step 4: Run the tests and see them pass**, then the full suite (all green).
- [ ] **Step 5: Commit** — `feat(core): versioned builds and release tag parsing`

---

### Task 2: Choosing the release to offer

**Files:**
- Create: `src/LiveWallpaper.Core/Updates/GitHubRelease.cs` (DTOs + `UpdateJsonContext`)
- Create: `src/LiveWallpaper.Core/Updates/UpdateSelector.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Updates/UpdateSelectorTests.cs`, fixture `tests/LiveWallpaper.Core.Tests/Fixtures/releases.json` (a trimmed real response: five releases v0.1.0-m1 … v0.4.0-m5, all pre-releases, each with its zip asset, `digest`, `size` and `browser_download_url`, plus one draft and one release with a tag that doesn't parse)

**Interfaces:**
- Consumes: `ReleaseVersion` (Task 1).
- Produces:
  - `public sealed record GitHubRelease(string TagName, string? Name, bool Draft, bool Prerelease, string HtmlUrl, IReadOnlyList<GitHubAsset> Assets)` and `public sealed record GitHubAsset(string Name, long Size, string? Digest, string BrowserDownloadUrl)`. JSON is snake_case: `[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]` on `public sealed partial class UpdateJsonContext` with `[JsonSerializable(typeof(IReadOnlyList<GitHubRelease>))]`. Unknown properties are ignored; null `assets` becomes an empty list.
  - `public sealed record UpdateOffer(ReleaseVersion Version, string Tag, string Title, Uri ReleasePage, Uri DownloadUri, long Size, byte[] Sha256)`. `Title` is `Name`, or `Tag` when `Name` is blank.
  - `public static class UpdateSelector { public static UpdateOffer? Pick(IReadOnlyList<GitHubRelease> releases, ReleaseVersion running, bool includeTestBuilds); }`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Pick_OffersTheHighestNewerRelease()            // fixture, running 0.3.1, test builds on -> v0.4.0-m5
[Fact] public void Pick_ReturnsNullWhenRunningIsNewest()          // running 0.4.0 -> null; running 0.9.0 -> null
[Fact] public void Pick_SkipsPrereleasesWhenTestBuildsOff()       // fixture (all prereleases) -> null
[Fact] public void Pick_OffersStableReleaseWithTestBuildsOff()    // add stable v0.5.0 -> offered
[Fact] public void Pick_IgnoresDrafts()                           // draft v9.0.0 with a good asset -> not offered
[Fact] public void Pick_IgnoresUnparseableTags()                  // "nightly" with a good asset -> not offered
[Fact] public void Pick_FallsBackWhenNewestHasNoUsableAsset()     // v0.6.0 with 0 assets, two matching assets, no digest, "md5:" digest, or bad hex -> v0.5.0 offered
[Fact] public void Pick_RejectsNonPositiveOrOversizeAssets()      // size 0 and size > 1 GB are not usable
[Fact] public void Pick_RejectsNonHttpsUrls()                     // http:// download or release page -> not usable
[Fact] public void Pick_DecodesDigestAndFillsOffer()              // Sha256 bytes == Convert.FromHexString(hex); Title falls back to Tag; ReleasePage == html_url
[Fact] public void Deserialize_ReadsRealResponseShape()           // fixture parses to 7 releases, first asset digest starts with "sha256:"
```

- [ ] **Step 2: Run and see them fail** (compile errors).
- [ ] **Step 3: Implement the DTOs, `UpdateJsonContext` and `UpdateSelector.Pick`.** An asset is usable when its name matches `LiveWallpaper-win-x64-*.zip` (ordinal, case-insensitive), exactly one asset in the release matches, `Digest` is `sha256:` plus 64 hex characters, `0 < Size <= 1 GB`, and both URLs are absolute `https`. Order the candidates by version, descending.
- [ ] **Step 4: Run and see them pass.**
- [ ] **Step 5: Commit** — `feat(core): pick the newest usable GitHub release`

---

### Task 3: The GitHub client (check and download)

**Files:**
- Create: `src/LiveWallpaper.Core/Updates/UpdateClient.cs`, `src/LiveWallpaper.Core/Updates/UpdateFailure.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Updates/UpdateClientTests.cs` (with a private `FakeHandler : HttpMessageHandler` that returns canned responses or throws)

**Interfaces:**
- Consumes: `UpdateSelector.Pick`, `UpdateOffer`, `UpdateJsonContext` (Task 2).
- Produces:
  - `public enum UpdateFailure { Offline, RateLimited, BadResponse, Mismatch, NotABuild, FolderNotWritable, FileInUse, RollbackFailed, PendingSwap, JournalUnreadable }`
  - `public static class UpdateMessages { public static string Describe(UpdateFailure failure, string appDirectory); }`: the copy from spec §5.8. Additions are the builder's calls: `BadResponse` → "GitHub sent an answer Live Wallpaper didn't understand. Try again later."; `RollbackFailed` and `JournalUnreadable` → "The update couldn't be undone. Your previous files are in {appDirectory}\.update\backup."; `PendingSwap` → "Finish or undo the last update first: reopen Live Wallpaper."
  - `public abstract record UpdateCheck { UpToDate; Available(UpdateOffer Offer); Failed(UpdateFailure Reason) }` (nested sealed records, private constructor, like `EngineCommand`).
  - `public sealed class UpdateClient(HttpClient http, Uri releasesUri)` with `public static readonly Uri DefaultReleasesUri`, `public static HttpClient CreateHttpClient(ReleaseVersion running, HttpMessageHandler? handler = null)` (sets both headers and no overall timeout), and:
    - `public Task<UpdateCheck> CheckAsync(ReleaseVersion running, bool includeTestBuilds, CancellationToken ct)`
    - `public Task<UpdateFailure?> DownloadAsync(UpdateOffer offer, string destinationPath, IProgress<long>? progress, CancellationToken ct)`: null means downloaded and verified. On cancellation it deletes the file and rethrows `OperationCanceledException`.
    - Optional constructor parameters for tests: `TimeSpan? apiTimeout = null, TimeSpan? stallTimeout = null` (defaults 15 s / 30 s).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Check_ReturnsAvailableForNewerRelease()      // fixture JSON, running 0.3.1 -> Available(v0.4.0)
[Fact] public async Task Check_ReturnsUpToDate()                       // running 0.4.0
[Fact] public async Task Check_SendsUserAgentAndAccept()               // handler captures request: UA "LiveWallpaper/0.3.1", Accept "application/vnd.github+json"
[Theory] [InlineData(403)] [InlineData(429)]
public async Task Check_MapsRateLimit(int status)                      // -> Failed(RateLimited)
[Fact] public async Task Check_MapsNetworkErrorToOffline()             // handler throws HttpRequestException -> Failed(Offline)
[Fact] public async Task Check_MapsApiTimeoutToOffline()               // handler delays past apiTimeout (50 ms in test) -> Failed(Offline), not OperationCanceledException
[Theory] [InlineData("<html>")] [InlineData("")] [InlineData("{}")] [InlineData("null")]
public async Task Check_MapsJunkToBadResponse(string body)             // Review Focus 5
[Fact] public async Task Check_Maps500ToBadResponse()
[Fact] public async Task Download_WritesVerifiedFileAndReportsProgress() // bytes match; progress last value == size
[Fact] public async Task Download_RejectsHashMismatch()                // -> Mismatch, file deleted
[Fact] public async Task Download_RejectsShortBody()                   // body 1 byte shorter than offer.Size -> Mismatch, file deleted (Review Focus 1)
[Fact] public async Task Download_RejectsLongerBody()                  // stops reading past Size -> Mismatch, file deleted
[Fact] public async Task Download_CancelDeletesPartialFile()           // cancel after first chunk -> OperationCanceledException, no file
[Fact] public async Task Download_StallMapsToOffline()                 // stream blocks past stallTimeout (50 ms) -> Offline, file deleted
[Fact] public async Task Download_MapsNetworkErrorToOffline()
[Fact] public void Describe_HasCopyForEveryFailure()                   // every enum value -> non-empty; FolderNotWritable includes the folder path
```

- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.** Check: `GetAsync` under a linked CTS with `CancelAfter(apiTimeout)`. A timeout (that CTS fired, but not the caller's `ct`) → `Offline`. Deserialize with `UpdateJsonContext`; `JsonException` or null → `BadResponse`. Download: `HttpCompletionOption.ResponseHeadersRead`; stream into a `FileStream` while feeding `IncrementalHash.CreateHash(HashAlgorithmName.SHA256)`. Each `ReadAsync` runs under a CTS reset to `stallTimeout`. Stop once more than `Size` bytes arrive. Compare the length and the hash with `CryptographicOperations.FixedTimeEquals`. Create the destination's directory first. Delete the file on every non-null result.
- [ ] **Step 4: Run and see them pass.**
- [ ] **Step 5: Commit** — `feat(core): check GitHub for updates and download verified zips`

---

### Task 4: Validating and extracting the zip

**Files:**
- Create: `src/LiveWallpaper.Core/Updates/UpdatePackage.cs`
- Test: `tests/LiveWallpaper.Core.Tests/Updates/UpdatePackageTests.cs` (builds zips in temp folders with `ZipArchive`; uses `TempDirectory`)

**Interfaces:**
- Consumes: `ReleaseVersion`, `UpdateFailure` (Tasks 1, 3).
- Produces: `public static class UpdatePackage` with:
  - `public static UpdateFailure? Extract(string zipPath, string stagingDirectory, ReleaseVersion expected)`: null means extracted and checked. It deletes `stagingDirectory` first if it exists, and deletes it again on any failure.
  - `public static readonly IReadOnlyList<string> RequiredFiles` = `["LiveWallpaper.exe", "LiveWallpaper.dll", "LiveWallpaper.Engine.exe"]`
  - Test-only overload parameters: `int maxEntries = 2000, long maxExpandedBytes = 2L << 30`.

- [ ] **Step 1: Write the failing tests.** The "good" zip contains `LiveWallpaper.exe` and `LiveWallpaper.Engine.exe` (a few bytes each), `LiveWallpaper.dll` (a copy of the test assembly file, `typeof(UpdatePackageTests).Assembly.Location`) and `runtimes/win-x64/native/a.dll`. Expected version = `ReleaseVersion.FromAssemblyVersion(typeof(UpdatePackageTests).Assembly.GetName().Version!)`, with a comment that the test assembly always has a version.

```csharp
[Fact] public void Extract_GoodZip_WritesAllFilesUnderStaging()       // null; files exist with same bytes, including the nested path
[Fact] public void Extract_ReplacesStaleStagingFolder()               // pre-existing staging/old.txt is gone afterwards
[Theory] [InlineData("../evil.txt")] [InlineData("/abs.txt")] [InlineData("C:/abs.txt")] [InlineData("a/../../evil.txt")]
public void Extract_RejectsPathsOutsideStaging(string entry)           // NotABuild; staging folder gone; nothing written outside
[Fact] public void Extract_RejectsMissingRequiredFile()                // each required file missing in turn -> NotABuild
[Fact] public void Extract_RejectsZipOfTheFolder()                     // everything under "LiveWallpaper-win-x64/" -> NotABuild (Review Focus 2)
[Fact] public void Extract_RejectsVersionMismatch()                    // expected = running version with Patch + 1 -> NotABuild
[Fact] public void Extract_RejectsDllThatIsNotAnAssembly()             // LiveWallpaper.dll = random bytes -> NotABuild
[Fact] public void Extract_RejectsTooManyEntries()                     // maxEntries 3 -> NotABuild
[Fact] public void Extract_RejectsTooLargeExpansion()                  // maxExpandedBytes 10 -> NotABuild (count actual bytes written, not the header's Length)
[Fact] public void Extract_RejectsCorruptZip()                         // random bytes as zip -> NotABuild
[Fact] public void Extract_ReportsUnwritableStaging()                  // Unix only (Assert.SkipWhen Windows): parent chmod 0555 -> FolderNotWritable (Review Focus 3)
```

- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.** Validate every entry before writing anything. Resolve `Path.GetFullPath(Path.Combine(staging, entry.FullName))` and require it to start with the staging full path plus a separator. Reject rooted names, and names containing `:` or `\`. Skip directory entries (names ending in `/`). Write through a counting copy that stops at `maxExpandedBytes`. Read the version with `AssemblyName.GetAssemblyName`, catching `BadImageFormatException`. `UnauthorizedAccessException` or `IOException` while creating or writing the staging folder → `FolderNotWritable`. `InvalidDataException` → `NotABuild`.
- [ ] **Step 4: Run and see them pass.**
- [ ] **Step 5: Commit** — `feat(core): validate and extract update zips safely`

---

### Task 5: The journaled swap, rollback and recovery

**Files:**
- Create: `src/LiveWallpaper.Core/Updates/FileSwap.cs`, `src/LiveWallpaper.Core/Updates/SwapJournal.cs`
- Modify: `src/LiveWallpaper.Core/Updates/GitHubRelease.cs`, adding `[JsonSerializable(typeof(SwapJournal))]` to `UpdateJsonContext`, or give the journal its own camelCase context (builder's call)
- Test: `tests/LiveWallpaper.Core.Tests/Updates/FileSwapTests.cs`; Windows: `tests/LiveWallpaper.Windows.Tests/FileSwapInUseTests.cs`

**Interfaces:**
- Consumes: `ReleaseVersion`, `UpdateFailure`.
- Produces:
  - `public enum SwapState { Swapping, Installed }`; `public sealed record SwapJournal(string OldVersion, string NewVersion, IReadOnlyList<string> Paths, SwapState State)`. Versions are stored as `ReleaseVersion.ToString()`.
  - `public abstract record SwapOutcome { Installed; RolledBack(string Path); RollbackFailed(string Path) }`
  - `public abstract record Recovery { Nothing; CleanedLeftovers; RolledBack; RollbackFailed; ReadyToFinish(ReleaseVersion NewVersion); CleanedMismatch; JournalUnreadable }`
  - `public sealed class FileSwap(string appDirectory, int retries = 5, TimeSpan? retryDelay = null, Action<string, string>? move = null)`. `move(source, destination)` defaults to `File.Move(source, destination, overwrite: false)`; tests inject failures through it. Members:
    - `public const string UpdateFolderName = ".update";` and the `UpdateDirectory`, `NewDirectory`, `BackupDirectory` and `JournalPath` properties
    - `public bool HasJournal { get; }`
    - `public SwapOutcome Swap(ReleaseVersion oldVersion, ReleaseVersion newVersion)`: swaps every file under `NewDirectory` (§5.5 steps 2–5)
    - `public Recovery Recover(ReleaseVersion running)`: the table in spec §5.6
    - `public bool Finish()`: deletes `UpdateDirectory`; false if it couldn't, and it's logged

- [ ] **Step 1: Write the failing tests** (temp app folder: `LiveWallpaper.exe`="old-exe", `LiveWallpaper.dll`="old-dll", `keep.txt`="mine"; `NewDirectory`: `LiveWallpaper.exe`="new-exe", `LiveWallpaper.dll`="new-dll", `sub/new.dll`="new-sub"; retryDelay 1 ms)

```csharp
[Fact] public void Swap_InstallsNewFilesAndBacksUpReplacedOnes()  // Installed; app has new-*, sub/new.dll; backup has old-exe/old-dll; keep.txt untouched; journal State == Installed with 3 paths
[Fact] public void Swap_WritesJournalBeforeFirstMove()            // move hook reads the journal on its first call: State == Swapping
[Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
public void Swap_FailureAtAnyMove_RestoresOriginalFolder(int failAt) // hook throws IOException on call #failAt, every retry -> RolledBack; folder byte-identical to before (keep.txt too); UpdateDirectory gone
[Fact] public void Swap_RetriesTransientFailures()                // hook fails twice then succeeds -> Installed
[Fact] public void Swap_FailedRollback_KeepsJournalAndBackup()    // forward move #2 fails always, then a rollback move fails -> RollbackFailed; journal State == Swapping; backup still there
[Fact] public void Recover_NoUpdateFolder_DoesNothing()           // Nothing
[Fact] public void Recover_LeftoversWithoutJournal_AreDeleted()   // only .update/new exists -> CleanedLeftovers; folder gone
[Fact] public void Recover_Swapping_RollsBack()                   // simulate crash: hook throws a non-IO exception at move #3 (propagates), then Recover -> RolledBack; folder as before
[Fact] public void Recover_Swapping_RollbackFailsAgain()          // -> RollbackFailed; nothing deleted
[Fact] public void Recover_InstalledMatchingVersion_IsReadyToFinish() // ReadyToFinish(0.5.1); backup kept
[Fact] public void Recover_InstalledOtherVersion_CleansUp()       // running 0.5.0, journal new 0.5.1 -> CleanedMismatch; folder gone
[Theory] [InlineData("not json")] [InlineData("{\"paths\":[\"../x\"]}")] [InlineData("rooted")]
public void Recover_BadJournal_TouchesNothing(string kind)        // JournalUnreadable; .update unchanged (Review Focus 4); "rooted" = a path made with Path.GetFullPath
[Fact] public void HasJournal_TrueOnlyWhileJournalExists()
[Fact] public void Finish_DeletesUpdateFolder()
```

Windows (`WindowsOnly.Require()`):

```csharp
[Fact] public void Swap_MovesAFileHeldOpenWithShareDelete()    // hold LiveWallpaper.dll open with FileShare.Read | FileShare.Delete (how a loaded image behaves) -> Installed
[Fact] public void Swap_FileHeldWithoutShareDelete_RollsBack()  // hold it with FileShare.Read only -> RolledBack; folder restored
```

- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.** Gather `Paths` as forward-slash relative paths, sorted ordinal, from `NewDirectory`. Write the journal with `AtomicFile` (temp file + `AtomicFile.Replace`). For each path, (a) if the app file exists, move it to backup (creating directories), then (b) move new → app. Record each completed step on an in-memory undo stack. Rollback pops the stack and does the inverse move (app → new, backup → app), with the same retries. A rollback is driven by the journal's `Paths`: a path whose app file and backup both exist means "restore it"; one with only a new file in the app folder and nothing in backup means "move it back to new". That makes recovery after a crash, with no in-memory stack, work the same way. Validate every journal path: not rooted, no `..` segment, resolves inside `appDirectory`.
- [ ] **Step 4: Run and see them pass** (Mac). Windows tests run on CI in Task 8.
- [ ] **Step 5: Commit** — `feat(core): journaled in-place file swap with rollback and recovery`

---

### Task 6: Update preferences in settings and IPC

**Files:**
- Modify: `src/LiveWallpaper.Core/Models/AppSettings.cs`, `src/LiveWallpaper.Core/Settings/SettingsStore.cs`, `src/LiveWallpaper.Core/Ipc/EngineMessages.cs:35`, `src/LiveWallpaper.Core/Ipc/EngineProtocol.cs`, `src/LiveWallpaper.Engine/EngineHost.cs:301-309`, `src/LiveWallpaper.App/Views/SettingsView.xaml.cs:76-79` (pass the current values through until Task 7 adds the switches)
- Test: `tests/LiveWallpaper.Core.Tests/SettingsStoreTests.cs`, `tests/LiveWallpaper.Core.Tests/Ipc/IpcTests.cs`

**Interfaces:**
- Produces:
  - `AppSettings.CheckForUpdatesOnOpen` (bool, default false) and `AppSettings.IncludeTestBuilds` (bool, default true).
  - `SetPreferences(FrameRateMode FrameRate, WallpaperScaling DefaultScaling, bool KeepRunningWhenAppCloses, bool CheckForUpdatesOnOpen, bool IncludeTestBuilds)`.
  - `EngineProtocol.Current = 2`.
  - `public AppSettings SettingsStore.ReadOnly()`: the settings if the file loads and validates, otherwise `new AppSettings()`. It never moves, renames or writes anything.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Load_FileWithoutUpdateFields_UsesDefaults()      // a v2 file written before this change (existing fixture style) -> Loaded; CheckForUpdatesOnOpen false; IncludeTestBuilds true; monitors intact
[Fact] public void SaveThenLoad_RoundTripsUpdateFields()
[Fact] public void ReadOnly_ReturnsSavedSettings()
[Fact] public void ReadOnly_CorruptFile_ReturnsDefaultsAndLeavesFileAlone() // bytes unchanged; no *.corrupt-* file; no new file
[Fact] public void ReadOnly_MissingFile_ReturnsDefaultsAndCreatesNothing()
[Fact] public void SetPreferences_RoundTripsOverIpc()                // all five fields
[Fact] public void Protocol_Version1EngineNeedsReplacement()         // NeedsReplacement(status with ProtocolVersion 1) == true
```

- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.** In `EngineHost`, the `SetPreferences` case also copies the two new fields. In `SettingsView`, build `SetPreferences` with the two new values from the last status (Task 7 replaces this with the switches).
- [ ] **Step 4: Run and see them pass**, then build the whole solution (0 warnings).
- [ ] **Step 5: Commit** — `feat: update preferences in settings and IPC protocol 2`

---

### Task 7: The app: update flow, finishing and the Settings UI

No unit tests: this is WPF and process glue over Tasks 1–6. It is verified by the build, CI, and the checklist in Task 8.

**Files:**
- Create: `src/LiveWallpaper.App/Services/UpdateService.cs`
- Create: `src/LiveWallpaper.Core/AppArguments.cs` + test `tests/LiveWallpaper.Core.Tests/AppArgumentsTests.cs` (the one testable piece here)
- Modify: `src/LiveWallpaper.Core/AppPaths.cs` (add `UpdatesDirectory = <DataDirectory>\updates`)
- Modify: `src/LiveWallpaper.App/App.xaml.cs`, `src/LiveWallpaper.App/MainWindow.xaml(.cs)`, `src/LiveWallpaper.App/Views/SettingsView.xaml(.cs)`

**Interfaces:**
- Consumes: everything from Tasks 1–6; `EngineConnection`, `EngineTakeover.StopOtherEngines`, `SingleAppInstance`.
- Produces:
  - `public sealed record AppArguments(bool OpenSettings, int? FinishUpdatePid)` with `public static AppArguments Parse(IReadOnlyList<string> args)`. It understands `--page settings` (existing behaviour; `App.xaml.cs` maps `OpenSettings` to `AppPage.Settings`) and `--finish-update <pid>`, where pid is a positive int; anything else is ignored.
  - `UpdateService(EngineConnection engine, string appDirectory)`:
    - `ReleaseVersion Running`, `string RunningDescription` (via `ReleaseVersion.Describe` on the entry assembly's `AssemblyInformationalVersionAttribute`)
    - `Task<UpdateCheck> CheckAsync(bool includeTestBuilds, CancellationToken ct)`
    - `Task<UpdateFailure> InstallAsync(UpdateOffer offer, IProgress<UpdateProgress> progress, CancellationToken ct)`: it only returns on failure. On success it starts the new exe and calls `Application.Current.Shutdown()`.
    - `public abstract record UpdateProgress { Downloading(long Received, long Total); Installing }`

- [ ] **Step 1: AppArguments tests (failing).** `Parse([])` → no settings, no pid; `["--page","settings"]` → settings; `["--finish-update","1234"]` → pid 1234; `["--finish-update","x"]`, `["--finish-update","-5"]` and `["--finish-update"]` → pid null; both flags together → both set.
- [ ] **Step 2: Implement `AppArguments`; tests pass.**
- [ ] **Step 3: `UpdateService.InstallAsync`, in this order.** Each step maps its failure to an `UpdateFailure` and logs `event=update-failed reason=…`.
  1. `HasJournal` → `PendingSwap`.
  2. Download to `AppPaths.UpdatesDirectory\download.zip`, reporting `Downloading`.
  3. `UpdatePackage.Extract(zip, swap.NewDirectory, offer.Version)`, then delete the zip. A failure here happens before the engine is touched.
  4. Report `Installing`. Send `Shutdown`, then poll `Process.GetProcessesByName(EngineTakeover.EngineProcessName)` until none remain (5 s). If any remain, `EngineTakeover.StopOtherEngines()`.
  5. `swap.Swap(Running, offer.Version)`. `RolledBack` → `await engine.EnsureRunningAsync`, return `FileInUse`. `RollbackFailed` → return `RollbackFailed` (don't start the engine: the folder is mixed).
  6. `Installed` → `Process.Start(<app>\LiveWallpaper.exe, ["--finish-update", Environment.ProcessId])`, log `event=update-installed from=… to=…`, `Shutdown()`.
- [ ] **Step 4: `App.OnStartup`.** Parse `AppArguments`. If `FinishUpdatePid` is set, wait up to 15 s for that process to exit (`Process.GetProcessById` + `WaitForExit`; `ArgumentException` means it has already exited) before `SingleAppInstance.TryAcquire`. After the lock is held, run `new FileSwap(AppContext.BaseDirectory).Recover(running)`:
  - `RolledBack` → start `LiveWallpaper.exe` (the old build, now in place), release the lock, `Shutdown()`, return.
  - `RollbackFailed` or `JournalUnreadable` → `MessageBox` with `UpdateMessages.Describe(RollbackFailed, dir)`, then continue starting.
  - `ReadyToFinish(v)` → pass `v` to `MainWindow`.
  - Everything else is logged.
- [ ] **Step 5: `MainWindow`.**
  - Takes `ReleaseVersion? finishing` and an `UpdateService`.
  - After `StartEngineAsync` returns `Running` with `finishing` set, call `swap.Finish()` and tell `SettingsView` to show "Updated to {v}." once.
  - Add an `ui:InfoBar x:Name="UpdateBanner"` (Severity Informational, closable) above `PageHost`, with the message "Live Wallpaper {v} is available." and a **View** button that navigates to Settings.
  - On open, if `SettingsStore.ReadOnly().CheckForUpdatesOnOpen`, run `CheckAsync` in the background. `Available` shows the banner; failures are only logged.
- [ ] **Step 6: `SettingsView`: the Updates section** (spec §5.3 sketch and copy). It goes after **Wallpaper** and follows the existing `SectionLabel`, `ui:Card` and `HelpText` styles:
  - Card 1: "Live Wallpaper {RunningDescription}", the **Check for updates** button and the status area (TextBlock, `ui:HyperlinkButton` Release notes, **Update** button, `ProgressBar`, **Cancel**). Drive it from one private enum or discriminated state with an exhaustive switch.
  - Cards 2 and 3: the switches "Check when the app opens" and "Get test builds". They're wired into `OnPreferenceChanged`, disabled without the engine, and loaded from the status (or from `SettingsStore.ReadOnly()` while the engine isn't running).
  - **Check for updates** and **Update** stay enabled without the engine.
  - Release notes: `Process.Start(new ProcessStartInfo(offer.ReleasePage.AbsoluteUri) { UseShellExecute = true })`.
  - Disable navigation away (and the window's close button) only during `Installing`.
- [ ] **Step 7: Build the whole solution with 0 warnings, and run all tests.**
- [ ] **Step 8: Commit** in two commits: `feat(app): install updates in place and finish after restart` (UpdateService, App, MainWindow finishing) and `feat(app): Updates section in Settings and update banner`.

---

### Task 8: Docs, checklist and CI

**Files:**
- Create: `docs/releasing.md` (spec §5.9)
- Modify: `README.md` (an "Updating" section: Settings → Check for updates; the first updater build is the last manual download; how to put `.update\backup` back by hand)
- Modify: `docs/windows-test-checklist.md` (new section "In-app updater (v0.5.0)", spec §6, plus how to restore `.update\backup` manually if the new build won't start)
- Modify: `docs/superpowers/specs/2026-11-19-live-wallpaper-design.md` §2 anti-goal line: add "(the in-app updater checks only when asked, or on open when the user turns that on)"

- [ ] **Step 1: Write the docs.**
- [ ] **Step 2: Push `feat/in-app-updater` and watch CI** (`gh run watch`). Expected: build and tests green (including `FileSwapInUseTests` on windows-latest), 0 warnings. A failing Windows test means re-diagnosing on the CI log, not patching blind.
- [ ] **Step 3: Commit** — `docs: releasing, updating and the updater checklist`
- [ ] **Step 4: Open the PR** against `feat/m5-rain-water`. Its body covers what changed, how to test it (the checklist section), and the two releases the user has to publish (`v0.5.0-updater`, then a version-only bump `v0.5.1-test`).
