# In-app updater — Design

Status: draft for review (2026-11-20). Branch `feat/in-app-updater`, based on the current tip of `feat/m5-rain-water` (PR #5, including the zoomable preview). The PR targets `feat/m5-rain-water`, stacked like #5 on #4.

## 1. Intent

Today every new build means downloading a zip, unzipping it into a new folder and running it from there. The user asked: "can we push updates directly to the app or do i always need to download a new folder?" The updater lets the app replace itself with a newer released build, in the folder it already runs from, with one click.

Who uses it: the user (testing every build on a Windows 11 24H2 laptop) and possibly a few coworkers who downloaded the portable zip.

## 2. Goals, non-goals, anti-goals

**Goals**
- Settings shows the running version and a **Check for updates** button. When a newer release exists, it shows the new version, its title, a **Release notes** link, and an **Update** button.
- **Update** downloads the release zip, verifies it, swaps the files in place, and restarts the app and the engine. Library, settings and the applied wallpaper carry over (they live in `%LOCALAPPDATA%\LiveWallpaper`, not in the app folder).
- Any failure before the new app starts leaves the old build in place and working, with a plain message saying what went wrong.
- An optional **Check when the app opens** switch (off by default).
- A **Get test builds** switch: when on, pre-releases are offered too.

**Non-goals**
- Automatic publishing: only builds someone deliberately releases on GitHub (`gh release create`) are offered. CI does not publish releases (user's decision).
- Background or scheduled checks, and checks from the engine. Only the app checks, and only when the user clicks or has opted in to the on-open check.
- Downgrades or picking an older version.
- Code signing, an installer, delta updates, an update framework (Velopack, Squirrel).
- Updating builds older than this one: v0.4.0-m5 and earlier have no updater, so the first updater build is downloaded by hand one last time.

**Anti-goals** (failure even if it works)
- Network traffic the user didn't trigger (design 2026-11-19 §2). The on-open check is opt-in and off by default.
- Running or installing anything that failed verification.
- A half-updated folder that won't start.
- Moving, deleting or overwriting files in the app folder that aren't part of Live Wallpaper (someone may have unzipped into Downloads or the Desktop).
- Any new NuGet dependency. `HttpClient`, `System.Text.Json`, `System.IO.Compression` and `System.Security.Cryptography` are in the BCL.

## 3. Constraints and facts this rests on

- **No version today.** No project sets `<Version>`, so every build reports 1.0.0.0. Release tags (`v0.1.0-m1` … `v0.4.0-m5`) are typed by hand.
- **Releases.** All five releases so far are pre-releases on the public repo `noahfgarrett/live-wallpaper`, each with one asset `LiveWallpaper-win-x64-<tag>.zip` (~67 MB). The GitHub REST API reports a `digest` (`sha256:<hex>`) and `size` for every asset, including the past ones, so no separate checksum file is needed. Unauthenticated API calls are allowed (60 per hour per IP); GitHub requires a `User-Agent` header.
- **Locked files.** On Windows a running exe and its loaded DLLs can't be overwritten or deleted, but can be renamed or moved to another folder on the same volume. The app (`LiveWallpaper.exe`) and the engine (`LiveWallpaper.Engine.exe`) are published into the same folder and share DLLs.
- **One app at a time.** `SingleAppInstance` turns a second `LiveWallpaper.exe` away while the first is running, so the new app must wait for the old one to exit.
- **Engine shutdown.** IPC `Shutdown` stops the engine's loop and it exits. On start, the app's `EngineConnection.EnsureRunningAsync` starts the engine from its own folder, and the engine restores the applied wallpapers from `settings.json`.
- **Settings ownership.** The engine is the only writer of `settings.json`. App preferences go through IPC `SetPreferences` and are disabled in Settings while the engine isn't running.
- **Start with Windows.** `StartupRegistration` stores the engine's full path in the HKCU Run key. An in-place update keeps the path, so the entry stays correct.
- **SmartScreen.** Files written by the app itself (via `HttpClient` and `ZipArchive`) don't get the Mark of the Web, so updated builds start without a SmartScreen prompt. Only the first manual download warns.
- **Testing.** Development is on a Mac. Portable logic goes in Core and is unit-tested there. Windows behaviour (renaming files in use) is tested on CI (windows-latest), and the full flow on the user's laptop with `docs/windows-test-checklist.md`.

## 4. Approaches

| | Approach | Trade-off |
|---|---|---|
| **A (chosen)** | **Swap in place, done by the running app.** Download and verify the zip, stop the engine, move each file the new zip replaces into a backup folder, move the new files in, start the new app and exit. The new app waits for the old one, finishes, and cleans up. Any failure moves the backup back. | One process, a standard technique. Renaming files in use works on NTFS but can fail on some USB-stick file systems or while antivirus holds a file; those cases roll back and say so. |
| B | **The new build installs itself.** Extract the zip to `%LOCALAPPDATA%`, start the staged copy with "install over this folder", exit; the staged copy backs up, copies itself in, restarts from the real folder. | Nothing is in use during the copy, but it adds an extra launch and a second app mode, and the install step runs untried code: if it has a bug, the user is back to downloading by hand. |
| — | PowerShell helper script | Dropped: execution policy and antivirus often block scripts that replace exe files; hard to test. |
| — | Velopack / Squirrel | Dropped: a new dependency, and it expects an installer layout, not a portable zip. |

The user picked **A**.

## 5. Decisions

### 5.1 Version number

- `Directory.Build.props` gets `<Version>0.5.0</Version>` (numeric `major.minor.patch` only). Every project, app and engine, gets the same version.
- The release tag is `v<Version>`, optionally followed by a label: `v0.5.0`, `v0.5.0-updater`, `v0.6.0-m6`. The label is only a name.
- **Comparison uses the numeric part only.** Labels are ignored, so every release must bump the number (the existing tags already do: 0.1.0, 0.2.0, 0.3.0, 0.3.1, 0.4.0). Comparing labels would order `m10` before `m9`.
- A tag that doesn't parse as `v<int>.<int>.<int>[-<label>]` is ignored.
- Settings shows `Version 0.5.0` and the short commit hash from `AssemblyInformationalVersion` (the SDK appends `+<sha>` by default).

### 5.2 Which release is offered

- `GET https://api.github.com/repos/noahfgarrett/live-wallpaper/releases?per_page=30`, with `User-Agent: LiveWallpaper/<version>` and `Accept: application/vnd.github+json`. (`/releases/latest` skips pre-releases, so it can't be used.)
- Ignore drafts. Ignore pre-releases unless **Get test builds** is on.
- Offer the release with the highest version that is higher than the running one and has exactly one asset named `LiveWallpaper-win-x64-*.zip` with a `sha256:` digest and a size.
- A newer release without a usable asset is skipped in favour of the next-newest usable one. If none is usable, the app says it's up to date.
- **Get test builds** is **on by default**, because every release so far is a pre-release and, with it off, nobody would ever be offered anything. (Builder's call; the user can flip the default.)

### 5.3 Settings page

A new **Updates** section at the bottom of Settings:

```
Updates
┌──────────────────────────────────────────────────────────────┐
│ Live Wallpaper 0.5.0 (a1b2c3d)               [Check for updates] │
│ You're up to date.                                              │
├──────────────────────────────────────────────────────────────┤
│ Check when the app opens                                  ( off ) │
│ Looks for a newer build each time you open this window.        │
├──────────────────────────────────────────────────────────────┤
│ Get test builds                                            ( on ) │
│ Also offers pre-releases, which haven't been tested yet.       │
└──────────────────────────────────────────────────────────────┘
```

The status line under the version shows one state at a time:

- idle: nothing
- checking: "Checking for updates…"
- up to date: "You're up to date."
- available: "**0.5.1** is available: <release title>." plus a **Release notes** link (opens the release page in the browser) and an **Update** button
- downloading: progress bar, "Downloading 34 of 67 MB", **Cancel**
- installing: "Installing. Live Wallpaper will restart." (no cancel; this takes a few seconds)
- failed: a plain message (§5.8) and the **Check for updates** button again

The two switches are saved in `settings.json` through IPC like the other preferences, and are disabled while the engine isn't running (existing pattern). **Check for updates** and **Update** work without the engine.

When the on-open check finds a release, a non-blocking banner (`ui:InfoBar`) appears at the top of the main window: "Live Wallpaper 0.5.1 is available." with a **View** button that opens Settings. A failed on-open check is logged and shows nothing.

### 5.4 Download and verification

1. Download the asset's `browser_download_url` to `%LOCALAPPDATA%\LiveWallpaper\updates\download.zip`, computing SHA-256 while streaming. Cancel deletes the partial file.
2. Refuse if the downloaded length differs from the API's `size`, if the size is over 1 GB, or if the hash differs from `digest`.
3. Open the zip and refuse unless:
   - every entry's path, once resolved, stays inside the staging folder (no `..` or absolute paths; zip slip);
   - `LiveWallpaper.exe`, `LiveWallpaper.dll` and `LiveWallpaper.Engine.exe` are at the zip root;
   - the zip has at most 2,000 entries and expands to at most 2 GB.
4. Extract into a staging folder **inside the app folder**: `<app>\.update\new\`. That puts it on the same volume, so the swap is a set of renames. It also checks early that the app folder is writable.
5. Read `LiveWallpaper.dll`'s assembly version from the staged copy (`AssemblyName.GetAssemblyName`) and refuse unless its numeric version equals the release tag's. That catches a zip attached to the wrong release.
6. Delete `download.zip`.

The hash protects against corrupt or truncated downloads. Authenticity rests on HTTPS to GitHub and on the repo owner's account, the same trust as downloading the zip by hand. Stronger checks, such as verifying GitHub build attestations, would need a Sigstore library and are out of scope.

### 5.5 The swap (old app)

The swap is driven by a journal, `<app>\.update\swap.json`, written atomically (`AtomicFile`) before the first move. It holds the old and new versions, the list of relative paths to swap, and a `state`: `Swapping`, then `Installed`. Its states decide what any later start does (§5.6). The backup is deleted only when the journal says the new build is running, never on a guess.

1. Ask the engine to shut down (IPC `Shutdown`), then wait up to 5 s for every `LiveWallpaper.Engine` process running from this folder to exit. If one doesn't, stop it the way `EngineTakeover.StopOtherEngines` does.
2. Write the journal with `state: Swapping`.
3. For each path in the journal, if a file with that relative path exists in the app folder, move it to the same relative path under `<app>\.update\backup\`. Then move the new file from `.update\new\` into place. Retry each move up to 5 times, 200 ms apart (antivirus often holds a newly written exe briefly).
4. If any move fails after its retries, **roll back**: undo every move in reverse order (new files out to `.update\new`, backup files back). If the rollback succeeds, delete `.update\`, restart the engine from the old build, and show the failure; the old build keeps running. If a rollback move also fails, keep the journal and backup, and show "The update couldn't be undone. Your previous files are in <app>\.update\backup." The next start retries the rollback.
5. Set the journal to `state: Installed`.
6. Start the new `<app>\LiveWallpaper.exe --finish-update <old pid>` and exit.

Files in the app folder that aren't in the new zip are left alone. Stale DLLs from an older build are harmless, because a self-contained app loads only what its `.deps.json` lists.

### 5.6 Finishing and recovery (every start)

Before the main window opens, but after the single-instance lock is held, the app reads `.update\swap.json`:

| Journal | Running version | What happens |
|---|---|---|
| none, but `.update\` exists | any | Leftovers from a failed download or extraction: delete `.update\`. |
| `Swapping` | any | The swap was interrupted (crash, power cut) or its rollback failed. Roll back from the journal, then restart the app (now the old build) and exit. If the rollback fails again, keep everything and show the "couldn't be undone" message. |
| `Installed` | equals the journal's new version | Finish: once the new engine answers, delete `.update\` and show "Updated to 0.5.1." once in Settings' status line. Until the engine answers, the backup stays. If it never answers in this run, the next start tries again. |
| `Installed` | doesn't equal the new version | The folder holds a build other than the one the journal installed (for example, someone copied files in by hand). Delete `.update\` and log it. |

`--finish-update <pid>` only adds one step: wait up to 15 s for that process to exit before taking the single-instance lock. Recovery runs the same way on a normal start, so a crash at any point is handled the next time the user opens the app.

A new update refuses to start while `.update\swap.json` exists ("Finish or undo the last update first: reopen Live Wallpaper."), so two backups can never collide.

If the new build fails to start at all, the old files are still in `.update\backup\`. The checklist explains how to move them back by hand. Automatic rollback after a failed start is out of scope (§7).

### 5.7 Code layout

- `LiveWallpaper.Core/Updates/` (portable, unit-tested on the Mac):
  - `ReleaseVersion`: parse and compare tags (§5.1).
  - `GitHubRelease` and `GitHubAsset` DTOs, source-generated JSON (add them to `CoreJsonContext` or a new context).
  - `UpdateSelector`: pick the release to offer (§5.2).
  - `UpdatePackage`: zip validation and extraction (§5.4, steps 3–5).
  - `FileSwap`: the journaled swap, rollback and recovery on a folder (§5.5–5.6), with the retry count and delay as parameters so tests run fast. Its tests cover each journal state, and a failure injected at every move index.
- `LiveWallpaper.App/Services/UpdateService.cs`: `HttpClient` calls, streaming hash, progress and cancellation, stopping the engine, starting the new app.
- `App.xaml.cs`: `--finish-update <pid>`, and the `.update` cleanup.
- `SettingsView`: the Updates section. `MainWindow`: the banner.
- `AppSettings` gains `CheckForUpdatesOnOpen` (false) and `IncludeTestBuilds` (true). `SetPreferences` gains both fields. Bump `EngineProtocol.Current` to 2, so an engine that doesn't know the fields is replaced. **Keep `AppSettings.CurrentSchemaVersion` at 2**: missing fields load as their defaults, and a bump would make `SettingsStore.Validate` reject existing files and reset them, losing the applied wallpaper.
- **The app reads these two settings itself, read-only**, because **Check for updates** and the on-open check must work without the engine. A new `SettingsStore` method parses `settings.json` and returns the defaults on any error, without renaming or writing the file. The engine stays the only writer. When the engine answers, its status report takes precedence.
- Tests: Core unit tests for everything above, using temp folders and in-memory zips. A Windows CI test runs `FileSwap` over a folder where one file is held open the way a running exe is (opened with `FileShare.Delete`). It checks the swap succeeds, and that rollback restores the folder when a move is made to fail.

### 5.8 Failure messages

| Case | Message |
|---|---|
| No network or GitHub unreachable | "Couldn't reach GitHub. Check your connection and try again." |
| Rate limited (HTTP 403/429) | "GitHub is limiting update checks right now. Try again in an hour." |
| Size or hash mismatch | "The download didn't match the release. Nothing was changed." |
| Zip fails validation or version mismatch | "That release's zip isn't a Live Wallpaper build. Nothing was changed." |
| App folder not writable | "Live Wallpaper can't write to its folder (<path>). Move the folder somewhere you own, like Documents, and try again." |
| A move failed and was rolled back | "A file was in use, so the update was undone. Close anything using the Live Wallpaper folder and try again." |

Every case logs `[update] event=… key=value` to the app log.

### 5.9 Releasing

New `docs/releasing.md` describes cutting a release:
1. Bump `<Version>` in `Directory.Build.props` and merge, or push to the branch being released.
2. Wait for green CI. Download the artifact with `gh run download <run> -n LiveWallpaper-win-x64 -D <dir>`.
3. Zip the folder's **contents** (files at the zip root) as `LiveWallpaper-win-x64-v<Version>[-label].zip`.
4. `gh release create v<Version>[-label] <zip> --prerelease --target <commit>` with notes.

README: add "Updating" (Settings → Check for updates) and note that the first updater build is the last manual download.

## 6. Testing the real flow

`docs/windows-test-checklist.md` gets an **In-app updater** section. It needs two releases built by CI: the updater build (for example `v0.5.0-updater`) and a later one with only the version bumped (for example `v0.5.1-test`). The steps are:
- Fresh install of 0.5.0; apply a wallpaper; turn on Start with Windows.
- Check for updates: 0.5.1 is offered; Release notes opens the page.
- Update: progress, restart, "Updated to 0.5.1", the wallpaper comes back, the Settings version reads 0.5.1, no `.update` folder is left, and the Run key still points at the same folder (sign out and in).
- Up to date: checking again says "You're up to date."
- Get test builds off: nothing is offered (both are pre-releases).
- Cancel mid-download: nothing changes, and no partial file is left.
- Offline: the GitHub message appears and nothing changes.
- Folder in use: open a file from the app folder in another program so it can't be moved, then update. It rolls back and shows the message, and the old build still works.
- Start with Windows from an older folder: if the Run key points at a v0.3/v0.4 folder, toggle Start with Windows off and on once from the updated build.

Releases are created by the user, or by a session the user explicitly approves (the last session's `gh release create` was blocked by the permission check).

## 7. Left to the builder

- Exact XAML layout and wording within the style of the existing Settings cards.
- Whether `GitHubRelease` DTOs share `CoreJsonContext` or get their own.
- Timeouts: API call 15 s; download with no per-request timeout but a stall timeout of 30 s without bytes.
- How the Windows test simulates a file in use (an open handle without `FileShare.Delete` makes a move fail; one with it lets the move succeed).

**Out of scope, noted for later:** automatic rollback when the new build fails to start (for example, the old app waits for a "started" signal and restores the backup if none comes); rewriting a Run key that points at a different folder.
