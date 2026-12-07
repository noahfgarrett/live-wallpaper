using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LiveWallpaper.App.Services;
using LiveWallpaper.Core.Ipc;

namespace LiveWallpaper.App.Views;

public partial class PerformanceView : UserControl
{
    private readonly EngineConnection _engine;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _busy;

    public PerformanceView(EngineConnection engine)
    {
        InitializeComponent();
        _engine = engine;
        _timer.Tick += async (_, _) => await RefreshAsync();
        IsVisibleChanged += async (_, _) =>
        {
            if (IsVisible)
            {
                await RefreshAsync();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        };
    }

    private static string FrameTimingText(FrameTimings timings) => string.Format(CultureInfo.CurrentCulture,
        "Drawing all screens takes {0:0.0} ms per frame. Frames start {1:0.0} ms late on average, {2:0.0} ms at worst.",
        timings.FrameMs, timings.TimerLateMs, timings.TimerLatePeakMs);

    private static string ScreenTimingText(MonitorTimings timings) => timings.GpuMs is { } gpu
        ? string.Format(CultureInfo.CurrentCulture, "Per frame: drawing {0:0.0} ms · Present {1:0.0} ms · graphics card {2:0.0} ms", timings.DrawMs, timings.PresentMs, gpu)
        : string.Format(CultureInfo.CurrentCulture, "Per frame: drawing {0:0.0} ms · Present {1:0.0} ms", timings.DrawMs, timings.PresentMs);

    private async Task RefreshAsync()
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        try
        {
            var status = await _engine.GetStatusAsync(CancellationToken.None);
            EngineWarning.IsOpen = status is null;
            if (status is null)
            {
                Fps.Text = Memory.Text = Cpu.Text = Particles.Text = "–";
                FrameTiming.Visibility = Visibility.Collapsed;
                Displays.ItemsSource = null;
                return;
            }
            Fps.Text = status.IsPaused ? "Paused" : $"{status.Fps:0} fps";
            Memory.Text = $"{status.PrivateBytes / (1024.0 * 1024.0):0} MB";
            Cpu.Text = $"{status.CpuPercent.ToString("0.0", CultureInfo.CurrentCulture)}%";
            Particles.Text = status.ActiveParticles.ToString("N0", CultureInfo.CurrentCulture);
            FrameTiming.Text = status.Timings is { } timings && !status.IsPaused ? FrameTimingText(timings) : string.Empty;
            FrameTiming.Visibility = FrameTiming.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var number = 0;
            Displays.ItemsSource = status.Monitors
                .OrderByDescending(m => m.IsPrimary)
                .Select(m =>
                {
                    var detail = m.Timings is { } t && !status.IsPaused ? ScreenTimingText(t) : string.Empty;
                    return new
                    {
                        Label = $"Display {++number}{(m.IsPrimary ? " (main)" : "")}, {m.Width}×{m.Height}",
                        State = !m.IsShown ? (m.LibraryItemId is null ? "No wallpaper set" : "Not shown")
                            : m.IsCovered ? "Paused: covered by a window"
                            : "Showing wallpaper",
                        Detail = detail,
                        DetailVisibility = detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
                    };
                })
                .ToList();
        }
        finally
        {
            _busy = false;
        }
    }
}
