# Releasing a build

The app's **Check for updates** reads this repo's GitHub Releases. It offers the highest-numbered release that is newer than the running build, and that has exactly one `LiveWallpaper-win-x64-*.zip` asset. Pre-releases count only when **Get test builds** is on (it is on by default). So a release must follow these steps exactly, or the updater won't offer it, or will refuse to install it.

1. **Bump the version.** Set `<Version>` in `Directory.Build.props` to a number higher than every earlier release, for example `0.5.0` → `0.5.1`.
   - Updates compare only the number: a label like `-m6` never makes a build newer.
   - Update the same number in `BuiltAssemblies_CarryTheProjectVersion` (`tests/LiveWallpaper.Core.Tests/Updates/ReleaseVersionTests.cs`), which checks that the build carries it.
   - Commit and push the bump to the branch being released.
2. **Wait for green CI** on that commit, then download its build:

   ```bash
   gh run download <run-id> -R noahfgarrett/live-wallpaper -n LiveWallpaper-win-x64 -D LiveWallpaper-win-x64
   ```

3. **Zip the folder's contents**, not the folder, so `LiveWallpaper.exe` sits at the zip's root. The updater refuses a zip whose files are inside a subfolder.

   ```bash
   cd LiveWallpaper-win-x64 && zip -r -X ../LiveWallpaper-win-x64-v0.5.1.zip . && cd ..
   ```

4. **Create the release.** The tag is `v<Version>`, optionally with a label (`v0.5.1`, `v0.6.0-m6`). The tag's number must equal `<Version>`, because the updater checks the zip's `LiveWallpaper.dll` version against the tag before installing.

   ```bash
   gh release create v0.5.1 LiveWallpaper-win-x64-v0.5.1.zip -R noahfgarrett/live-wallpaper --prerelease --target <commit> --title "v0.5.1: …" --notes-file notes.md
   ```

   Leave out `--prerelease` for a build that has been tested on Windows.

GitHub publishes each asset's SHA-256 (its `digest`), and the updater verifies the download against it, so no checksum file is needed.

**Before the updater existed:** builds v0.4.1-m5 and older can't update themselves. The first build with the updater (0.5.0) is the last one downloaded by hand.
