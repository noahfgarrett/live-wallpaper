using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using LiveWallpaper.Core;
using LiveWallpaper.Core.Diagnostics;
using LiveWallpaper.Core.Ipc;
using LiveWallpaper.Core.Updates;
using LiveWallpaper.Windows;

namespace LiveWallpaper.App.Services;

/// <summary>Progress of an update for the Settings page.</summary>
public abstract record UpdateProgress
{
    private UpdateProgress()
    {
    }

    public sealed record Downloading(long Received, long Total) : UpdateProgress;

    /// <summary>Downloaded; the zip is being checked and extracted. Cancel no longer applies.</summary>
    public sealed record Verifying : UpdateProgress;

    /// <summary>The engine is stopping and files are being swapped; this can't be cancelled.</summary>
    public sealed record Installing : UpdateProgress;
}

/// <summary>
/// Checks GitHub for a newer build and installs it in place: download and verify, extract into <c>.update/new</c>, stop the
/// engine, swap the files, then start the new build with <c>--finish-update</c> and exit (spec 2026-11-20 §5.4–5.6).
/// </summary>
public sealed class UpdateService(EngineConnection engine, string appDirectory) : IDisposable
{
    public const string AppExeName = "LiveWallpaper.exe";

    private static readonly TimeSpan s_engineExitBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_engineExitPoll = TimeSpan.FromMilliseconds(200);

    private readonly Lazy<HttpClient> _http = new(() => UpdateClient.CreateHttpClient(Running));

    /// <summary>The running build's version, from the app assembly's version.</summary>
    public static ReleaseVersion Running { get; } =
        ReleaseVersion.FromAssemblyVersion(typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>The running version with its short commit, for example "0.5.0 (a1b2c3d)".</summary>
    public static string RunningDescription { get; } =
        ReleaseVersion.Describe(typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public string AppDirectory => appDirectory;

    /// <summary>
    /// True from stopping the engine until the swap has finished or been undone. Closing the window then would kill the swap
    /// half-way, so the main window refuses to close; it is still true while the app restarts into the new build.
    /// </summary>
    public bool IsInstalling { get; private set; }

    /// <summary>True once the new build has been started and this app is shutting down.</summary>
    public bool IsRestarting { get; private set; }

    private UpdateClient Client => new(_http.Value, UpdateClient.DefaultReleasesUri);

    public FileSwap CreateSwap() => new(appDirectory);

    public Task<UpdateCheck> CheckAsync(bool includeTestBuilds, CancellationToken ct) =>
        Client.CheckAsync(Running, includeTestBuilds, ct);

    /// <summary>
    /// Downloads, verifies and installs <paramref name="offer"/>. Returns the failure when the update didn't happen; on success
    /// it starts the new build and shuts this app down, and returns null. Cancellation only works while downloading.
    /// </summary>
    public async Task<UpdateFailure?> InstallAsync(UpdateOffer offer, IProgress<UpdateProgress> progress, CancellationToken ct)
    {
        var swap = CreateSwap();
        if (swap.HasJournal)
        {
            return UpdateFailure.PendingSwap;
        }
        Log.Info("update", $"event=install-start from={Running} to={offer.Version} tag={offer.Tag}");

        var zip = Path.Combine(AppPaths.UpdatesDirectory, "download.zip");
        var downloaded = await Client.DownloadAsync(offer, zip, new DownloadProgress(progress, offer.Size), ct).ConfigureAwait(false);
        if (downloaded is { } downloadFailure)
        {
            return downloadFailure;
        }
        progress.Report(new UpdateProgress.Verifying());
        var extracted = await Task.Run(() => UpdatePackage.Extract(zip, swap.NewDirectory, offer.Version), CancellationToken.None).ConfigureAwait(false);
        TryDelete(zip);
        if (extracted is { } extractFailure)
        {
            return extractFailure;
        }
        if (ct.IsCancellationRequested)
        {
            // Cancel pressed while the zip was being extracted: nothing in the app folder has changed yet.
            swap.Recover(Running);
            Log.Info("update", "event=install-cancelled stage=extracted");
            ct.ThrowIfCancellationRequested();
        }

        IsInstalling = true;
        try
        {
            return await InstallStagedAsync(swap, offer, progress).ConfigureAwait(false);
        }
        finally
        {
            // Stays true only while the app shuts down into the new build.
            IsInstalling = IsRestarting;
        }
    }

    /// <summary>Stops the engine and swaps the staged build in; restarts into it, or undoes the swap and restarts the engine.</summary>
    private async Task<UpdateFailure?> InstallStagedAsync(FileSwap swap, UpdateOffer offer, IProgress<UpdateProgress> progress)
    {
        progress.Report(new UpdateProgress.Installing());
        await StopEngineAsync().ConfigureAwait(false);
        if (!UpdatePackage.HasRequiredFiles(swap.NewDirectory))
        {
            // Antivirus can quarantine a freshly extracted, unsigned exe; checked as late as possible, never install without it.
            swap.Recover(Running);
            await engine.EnsureRunningAsync(CancellationToken.None).ConfigureAwait(false);
            return UpdateFailure.NotABuild;
        }
        SwapOutcome outcome;
        try
        {
            outcome = await Task.Run(() => swap.Swap(Running, offer.Version), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Failed outside a file move (clearing an old backup, or writing the journal): let recovery undo whatever is on disk.
            Log.Error("update", "event=install-error", ex);
            outcome = swap.Recover(Running) is Recovery.RollbackFailed or Recovery.JournalUnreadable
                ? new SwapOutcome.RollbackFailed(swap.JournalPath)
                : new SwapOutcome.RolledBack(swap.JournalPath);
        }
        switch (outcome)
        {
            case SwapOutcome.Installed:
                RestartIntoNewBuild();
                return null;
            case SwapOutcome.RolledBack rolledBack:
                Log.Info("update", $"event=install-rolled-back path={rolledBack.Path}");
                await engine.EnsureRunningAsync(CancellationToken.None).ConfigureAwait(false);
                return UpdateFailure.FileInUse;
            case SwapOutcome.RollbackFailed failed:
                Log.Info("update", $"event=install-rollback-failed path={failed.Path}");
                return UpdateFailure.RollbackFailed;
            default:
                throw new UnreachableException();
        }
    }

    public void Dispose()
    {
        if (_http.IsValueCreated)
        {
            _http.Value.Dispose();
        }
    }

    /// <summary>Asks the engine to exit, waits for every engine process to go, and stops any that won't.</summary>
    private async Task StopEngineAsync()
    {
        await engine.SendAsync(new Shutdown(), CancellationToken.None).ConfigureAwait(false);
        var waiting = Stopwatch.StartNew();
        while (waiting.Elapsed < s_engineExitBudget)
        {
            if (!IsEngineRunning())
            {
                Log.Info("update", "event=engine-stopped");
                return;
            }
            await Task.Delay(s_engineExitPoll, CancellationToken.None).ConfigureAwait(false);
        }
        Log.Info("update", "event=engine-stop-forced");
        EngineTakeover.StopOtherEngines();
    }

    private static bool IsEngineRunning()
    {
        var processes = Process.GetProcessesByName(EngineTakeover.EngineProcessName);
        foreach (var process in processes)
        {
            process.Dispose();
        }
        return processes.Length > 0;
    }

    /// <summary>
    /// Starts the new build, which waits for this process to exit, finishes the update and opens Settings. If it can't be
    /// started, the update still finishes the next time the user opens the app, so say that and exit anyway: this process's
    /// files have been replaced on disk.
    /// </summary>
    private void RestartIntoNewBuild()
    {
        var start = new ProcessStartInfo(Path.Combine(appDirectory, AppExeName)) { UseShellExecute = false };
        start.ArgumentList.Add("--finish-update");
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add("--page");
        start.ArgumentList.Add("settings");
        IsRestarting = true;
        try
        {
            using var _ = Process.Start(start);
            Log.Info("update", "event=restarting");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Error("update", "event=restart-failed", ex);
            System.Windows.Application.Current.Dispatcher.Invoke(() => System.Windows.MessageBox.Show(
                "Live Wallpaper was updated. Open it again to finish.", "Live Wallpaper",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information));
        }
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() => System.Windows.Application.Current.Shutdown());
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("update", "event=delete-download-failed", ex);
        }
    }

    private sealed class DownloadProgress(IProgress<UpdateProgress> target, long total) : IProgress<long>
    {
        public void Report(long value) => target.Report(new UpdateProgress.Downloading(value, total));
    }
}
