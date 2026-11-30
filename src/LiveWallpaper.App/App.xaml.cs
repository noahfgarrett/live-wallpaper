using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using LiveWallpaper.App.Services;
using LiveWallpaper.Core;
using LiveWallpaper.Core.Diagnostics;
using LiveWallpaper.Core.Ipc;
using LiveWallpaper.Core.Updates;
using LiveWallpaper.Windows;

namespace LiveWallpaper.App;

public partial class App : Application
{
    private SingleAppInstance? _instance;
    private EventWaitHandle? _exitSignal;
    private EventWaitHandle? _activateSignal;
    private RegisteredWaitHandle? _exitWait;
    private RegisteredWaitHandle? _activateWait;
    private DateTime _lastErrorDialogUtc = DateTime.MinValue;
    private UpdateService? _updates;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Log.Initialize(new RollingLog(AppPaths.LogDirectory, "app"), Environment.GetEnvironmentVariable("LIVEWALLPAPER_DEBUG") == "1");

        var args = AppArguments.Parse(e.Args);
        if (args.FinishUpdatePid is { } previous)
        {
            WaitForPreviousBuild(previous);
        }

        _instance = SingleAppInstance.TryAcquire(SingleAppInstance.AppMutexName);
        if (_instance is null)
        {
            SingleAppInstance.SignalExisting();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        _exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, AppSignals.AppExitEventName);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitSignal, (_, _) => Dispatcher.BeginInvoke(Shutdown), null, Timeout.Infinite, executeOnlyOnce: true);
        _activateSignal = SingleAppInstance.CreateActivationEvent();
        _activateWait = ThreadPool.RegisterWaitForSingleObject(_activateSignal, (_, _) => Dispatcher.BeginInvoke(BringToFront), null, Timeout.Infinite, executeOnlyOnce: false);

        var finishing = RecoverFromEarlierUpdate();
        if (finishing is RecoveryAction.Restart)
        {
            return;
        }

        var startPage = args.OpenSettings ? AppPage.Settings : AppPage.Library;
        var engine = new EngineConnection(new EngineClient(EnginePipe.Name), Path.Combine(AppContext.BaseDirectory, "LiveWallpaper.Engine.exe"));
        _updates = new UpdateService(engine, AppContext.BaseDirectory);
        var window = new MainWindow(engine, startPage, _updates, (finishing as RecoveryAction.Finish)?.Version);
        MainWindow = window;
        window.Show();
        Log.Info("app", "event=start");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exitWait?.Unregister(null);
        _activateWait?.Unregister(null);
        _exitSignal?.Dispose();
        _activateSignal?.Dispose();
        _instance?.Dispose();
        _updates?.Dispose();
        base.OnExit(e);
    }

    /// <summary>After an in-place update, the previous build may still be exiting; it holds the single-instance lock until then.</summary>
    private static void WaitForPreviousBuild(int processId)
    {
        try
        {
            using var previous = Process.GetProcessById(processId);
            if (!previous.WaitForExit(TimeSpan.FromSeconds(15)))
            {
                Log.Info("update", $"event=previous-build-still-running pid={processId}");
            }
        }
        catch (ArgumentException)
        {
            // It has already exited.
        }
        catch (InvalidOperationException)
        {
            // It exited while we were looking at it.
        }
    }

    /// <summary>
    /// Finishes, undoes or cleans up whatever an earlier update left in the app folder (spec 2026-11-20 §5.6). Runs before the
    /// main window, with the single-instance lock held.
    /// </summary>
    private RecoveryAction RecoverFromEarlierUpdate()
    {
        var directory = AppContext.BaseDirectory;
        var recovery = new FileSwap(directory).Recover(UpdateService.Running);
        Log.Info("update", $"event=recovery result={recovery.GetType().Name}");
        switch (recovery)
        {
            case Recovery.RolledBack:
                // The folder holds the previous build again; this process is the build that was being installed.
                _instance?.Dispose();
                _instance = null;
                try
                {
                    using var _ = Process.Start(new ProcessStartInfo(Path.Combine(directory, UpdateService.AppExeName)) { UseShellExecute = false });
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    Log.Error("update", "event=restart-after-rollback-failed", ex);
                }
                Shutdown();
                return new RecoveryAction.Restart();
            case Recovery.RollbackFailed or Recovery.JournalUnreadable:
                MessageBox.Show(UpdateMessages.Describe(UpdateFailure.RollbackFailed, directory), "Live Wallpaper", MessageBoxButton.OK, MessageBoxImage.Warning);
                return new RecoveryAction.Continue();
            case Recovery.ReadyToFinish ready:
                return new RecoveryAction.Finish(ready.NewVersion);
            case Recovery.Nothing or Recovery.CleanedLeftovers or Recovery.CleanedMismatch:
                return new RecoveryAction.Continue();
            default:
                throw new UnreachableException();
        }
    }

    private abstract record RecoveryAction
    {
        private RecoveryAction()
        {
        }

        public sealed record Continue : RecoveryAction;

        public sealed record Restart : RecoveryAction;

        public sealed record Finish(ReleaseVersion Version) : RecoveryAction;
    }

    private void BringToFront()
    {
        if (MainWindow is not { } window)
        {
            return;
        }
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        window.Show();
        window.Activate();
        window.Topmost = true;
        window.Topmost = false;
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("app", "event=unhandled", e.Exception);
        e.Handled = true;
        if (DateTime.UtcNow - _lastErrorDialogUtc < TimeSpan.FromSeconds(30))
        {
            return;
        }
        _lastErrorDialogUtc = DateTime.UtcNow;
        MessageBox.Show("Something went wrong. The details are in the Live Wallpaper log.", "Live Wallpaper", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
