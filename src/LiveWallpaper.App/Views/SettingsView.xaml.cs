using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LiveWallpaper.App.Services;
using LiveWallpaper.Core;
using LiveWallpaper.Core.Diagnostics;
using LiveWallpaper.Core.Ipc;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Settings;
using LiveWallpaper.Core.Updates;
using LiveWallpaper.Windows;

namespace LiveWallpaper.App.Views;

public partial class SettingsView : UserControl
{
    private const double BytesPerMegabyte = 1024 * 1024;

    private readonly EngineConnection _engine;
    private readonly UpdateService _updates;
    private readonly Action<bool> _setUpdating;
    private readonly StartupRegistration _startup = new();
    private bool _loading;
    private UpdateUi _update = new UpdateUi.Idle();
    private CancellationTokenSource? _download;

    public SettingsView(EngineConnection engine, UpdateService updates, Action<bool> setUpdating)
    {
        InitializeComponent();
        _engine = engine;
        _updates = updates;
        _setUpdating = setUpdating;
        VersionText.Text = $"Live Wallpaper {UpdateService.RunningDescription}";
        Show(_update);
        IsVisibleChanged += async (_, _) =>
        {
            if (IsVisible)
            {
                await LoadAsync();
            }
        };
    }

    /// <summary>Shows "Updated to …" once, after the new build finished an in-place update.</summary>
    public void ShowUpdated(ReleaseVersion version) => Show(new UpdateUi.Updated(version));

    /// <summary>Shows an offer found by the on-open check, unless an update is already under way here.</summary>
    public void ShowOffer(UpdateOffer offer)
    {
        if (_update is UpdateUi.Idle or UpdateUi.UpToDate or UpdateUi.Failed)
        {
            Show(new UpdateUi.Available(offer));
        }
    }

    private async Task LoadAsync()
    {
        _loading = true;
        StartWithWindows.IsChecked = _startup.IsEnabled();
        var status = await _engine.GetStatusAsync(CancellationToken.None);
        EngineWarning.IsOpen = status is null;
        KeepRunning.IsEnabled = FrameRate.IsEnabled = DefaultScaling.IsEnabled = CheckOnOpen.IsEnabled = GetTestBuilds.IsEnabled = status is not null;
        // Without the engine the update switches can't be saved, but Check for updates still needs their current values.
        var settings = status?.Settings ?? new SettingsStore(AppPaths.SettingsFile, TimeProvider.System).ReadOnly();
        CheckOnOpen.IsChecked = settings.CheckForUpdatesOnOpen;
        GetTestBuilds.IsChecked = !settings.SkipTestBuilds;
        if (status is not null)
        {
            KeepRunning.IsChecked = status.Settings.KeepRunningWhenAppCloses;
            Select(FrameRate, status.Settings.FrameRate.ToString());
            Select(DefaultScaling, status.Settings.DefaultScaling.ToString());
        }
        ErrorText.Text = string.Empty;
        _loading = false;
    }

    private void OnStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        try
        {
            if (StartWithWindows.IsChecked == true)
            {
                _startup.Enable(_engine.EngineExePath);
            }
            else
            {
                _startup.Disable();
            }
            ErrorText.Text = string.Empty;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            ErrorText.Text = "Windows didn't allow the startup setting to change.";
        }
    }

    private async void OnPreferenceChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var request = new SetPreferences(
            Enum.TryParse<FrameRateMode>(SelectedTag(FrameRate), out var fps) ? fps : FrameRateMode.Fps60,
            Enum.TryParse<WallpaperScaling>(SelectedTag(DefaultScaling), out var scaling) ? scaling : WallpaperScaling.Fill,
            KeepRunning.IsChecked == true,
            CheckOnOpen.IsChecked == true,
            GetTestBuilds.IsChecked != true);
        var response = await _engine.SendAsync(request, CancellationToken.None);
        ErrorText.Text = response switch
        {
            Ok => string.Empty,
            Failed failed => failed.Message,
            _ => "The wallpaper engine didn't respond, so the change wasn't saved.",
        };
    }

    private async void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        Show(new UpdateUi.Checking());
        var check = await _updates.CheckAsync(GetTestBuilds.IsChecked == true, CancellationToken.None);
        Show(check switch
        {
            UpdateCheck.UpToDate => new UpdateUi.UpToDate(),
            UpdateCheck.Available available => new UpdateUi.Available(available.Offer),
            UpdateCheck.Failed failed => new UpdateUi.Failed(UpdateMessages.Describe(failed.Reason, _updates.AppDirectory)),
            _ => throw new UnreachableException(),
        });
    }

    private async void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (_update is not UpdateUi.Available { Offer: var offer })
        {
            return;
        }
        _download = new CancellationTokenSource();
        Show(new UpdateUi.Downloading(offer, 0, offer.Size));
        var progress = new Progress<UpdateProgress>(p =>
        {
            switch (p)
            {
                case UpdateProgress.Downloading downloading when _update is UpdateUi.Downloading:
                    Show(new UpdateUi.Downloading(offer, downloading.Received, downloading.Total));
                    break;
                case UpdateProgress.Verifying when _update is UpdateUi.Downloading:
                    Show(new UpdateUi.Verifying());
                    break;
                case UpdateProgress.Installing:
                    _setUpdating(true);
                    Show(new UpdateUi.Installing());
                    break;
            }
        });
        try
        {
            if (await _updates.InstallAsync(offer, progress, _download.Token) is { } failure)
            {
                Show(new UpdateUi.Failed(UpdateMessages.Describe(failure, _updates.AppDirectory)));
                _setUpdating(false);
            }
        }
        catch (OperationCanceledException)
        {
            Show(new UpdateUi.Available(offer));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Error("update", "event=install-error", ex);
            Show(new UpdateUi.Failed(UpdateMessages.Describe(UpdateFailure.FolderNotWritable, _updates.AppDirectory)));
            _setUpdating(false);
        }
        finally
        {
            _download.Dispose();
            _download = null;
        }
    }

    private void OnCancelUpdate(object sender, RoutedEventArgs e) => _download?.Cancel();

    private void OnReleaseNotes(object sender, RoutedEventArgs e)
    {
        if (_update is not UpdateUi.Available { Offer: var offer })
        {
            return;
        }
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(offer.ReleasePage.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error("update", "event=open-release-notes-failed", ex);
        }
    }

    private void Show(UpdateUi state)
    {
        _update = state;
        var (status, isBusy) = state switch
        {
            UpdateUi.Idle => (string.Empty, false),
            UpdateUi.Checking => ("Checking for updates…", true),
            UpdateUi.UpToDate => ("You're up to date.", false),
            UpdateUi.Available available => ($"{available.Offer.Version} is available: {available.Offer.Title}.", false),
            UpdateUi.Downloading downloading => ($"Downloading {Megabytes(downloading.Received)} of {Megabytes(downloading.Total)} MB", true),
            UpdateUi.Verifying => ("Checking the download…", true),
            UpdateUi.Installing => ("Installing. Live Wallpaper will restart.", true),
            UpdateUi.Failed failed => (failed.Message, false),
            UpdateUi.Updated updated => ($"Updated to {updated.Version}.", false),
            _ => throw new UnreachableException(),
        };
        UpdateStatus.Text = status;
        UpdateStatus.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        CheckButton.IsEnabled = !isBusy;
        OfferActions.Visibility = state is UpdateUi.Available ? Visibility.Visible : Visibility.Collapsed;
        DownloadRow.Visibility = state is UpdateUi.Downloading or UpdateUi.Verifying or UpdateUi.Installing ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = state is UpdateUi.Downloading;
        DownloadProgress.IsIndeterminate = state is UpdateUi.Verifying or UpdateUi.Installing;
        DownloadProgress.Value = state is UpdateUi.Downloading { Total: > 0 } d ? (double)d.Received / d.Total : 0;
    }

    private static string Megabytes(long bytes) => (bytes / BytesPerMegabyte).ToString("0", CultureInfo.CurrentCulture);

    private static string? SelectedTag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private static void Select(ComboBox box, string tag)
    {
        foreach (ComboBoxItem item in box.Items)
        {
            if ((string)item.Tag == tag)
            {
                box.SelectedItem = item;
            }
        }
    }

    /// <summary>What the Updates card shows; one state at a time (spec 2026-11-20 §5.3).</summary>
    private abstract record UpdateUi
    {
        private UpdateUi()
        {
        }

        public sealed record Idle : UpdateUi;

        public sealed record Checking : UpdateUi;

        public sealed record UpToDate : UpdateUi;

        public sealed record Available(UpdateOffer Offer) : UpdateUi;

        public sealed record Downloading(UpdateOffer Offer, long Received, long Total) : UpdateUi;

        public sealed record Verifying : UpdateUi;

        public sealed record Installing : UpdateUi;

        public sealed record Failed(string Message) : UpdateUi;

        public sealed record Updated(ReleaseVersion Version) : UpdateUi;
    }
}
