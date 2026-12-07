using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using LiveWallpaper.Core;
using LiveWallpaper.Core.Desktop;
using LiveWallpaper.Core.Diagnostics;
using LiveWallpaper.Core.Geometry;
using LiveWallpaper.Core.Ipc;
using LiveWallpaper.Core.Library;
using LiveWallpaper.Core.Lights;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Rendering;
using LiveWallpaper.Core.Settings;
using LiveWallpaper.Media;
using LiveWallpaper.Rendering;
using LiveWallpaper.Windows;
using SharpGen.Runtime;
using Vortice.Direct3D11;

namespace LiveWallpaper.Engine;

public sealed class EngineHost
{
    public const string AppExeName = "LiveWallpaper.exe";
    public const string IconFileName = "LiveWallpaper.ico";

    private const uint AttachmentCheckIntervalMs = 5000;
    // Catches maximizing and full-screen toggles, which raise no cheap window event. One pass over the visible windows.
    private const uint CoverageCheckIntervalMs = 1000;
    private const double MaxFrameDeltaSeconds = 0.1;
    private const double PowerCheckIntervalSeconds = 2;
    private const int RecentItemCount = 8;

    private static readonly TimeSpan TakeoverConnectTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan TakeoverAnswerGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TakeoverCloseTimeout = TimeSpan.FromSeconds(5);

    private readonly GpuDevice _gpu;
    private readonly ImageQuadRenderer _background;
    private readonly SettingsStore _store = new(AppPaths.SettingsFile, TimeProvider.System);
    private readonly LibraryStore _library = new(AppPaths.LibraryDirectory, TimeProvider.System);
    private readonly AttachRetryPolicy _retry = new();
    private readonly List<ActiveWallpaper> _wallpapers = [];
    private readonly Dictionary<Guid, LightsDetector> _lightsDetectors = [];
    // Bulbs found before a rebuild, by photo, regions and Sensitivity, so a rebuild shows them at once instead of going
    // dark until a new detection finishes. Kept to the keys the latest build uses. Engine UI thread only.
    private readonly Dictionary<LightsKey, LightList> _lightsFound = [];
    private readonly ConcurrentQueue<PendingRequest> _requests = new();
    private readonly EngineDiagnostics _diagnostics = new();
    private readonly FrameSchedule _schedule = new();
    private readonly WindowedAverage _timerLate = new();
    private readonly WindowedAverage _frameTime = new();
    // Monitor ids whose wallpaper a maximized or full-screen window hides; the engine doesn't draw them. Engine UI thread only.
    private readonly HashSet<string> _covered = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly int _uiThreadId = Environment.CurrentManagedThreadId;
    private readonly RenderLoop _loop;
    private DesktopAttachPlan _plan = new DesktopAttachPlan.Unsupported("Not attached yet.");
    private AppSettings _settings = new();
    private TrayIcon? _tray;
    private string? _problem;
    private volatile bool _stopping;
    private bool _paused;
    private bool _needsPresent;
    // Set by a detection worker when it publishes a new bulb list; the next frame presents it even if nothing animates.
    private int _lightsPublished;
    private bool _onBattery;
    private double _lastFrameSeconds;
    private double _lastPowerCheckSeconds = double.NegativeInfinity;
    private double _refreshHz = 60;

    private EngineHost(GpuDevice gpu, ImageQuadRenderer background, RenderLoop loop)
    {
        _gpu = gpu;
        _background = background;
        _loop = loop;
    }

    public static int Run()
    {
        using var instance = EngineTakeover.TryTakeOver(SingleInstance.EngineMutexName, CurrentEngineAnswers, TakeoverAnswerGrace, TakeoverCloseTimeout, EngineTakeover.StopOtherEngines);
        if (instance is null)
        {
            return 0;
        }

        var marker = new UncleanShutdownMarker(AppPaths.RunningMarkerFile);
        if (marker.WasUncleanShutdown())
        {
            Log.Info("engine", "event=recover-unclean-shutdown");
            DesktopRestorer.RestoreDesktop();
        }
        marker.MarkRunning();
        Log.Info("engine", $"event=start version={typeof(EngineHost).Assembly.GetName().Version} os={Environment.OSVersion.Version}");

        using var gpu = CreateGpu();
        using var background = new ImageQuadRenderer(gpu);
        using var loop = new RenderLoop();
        var host = new EngineHost(gpu, background, loop);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => host.OnCrash(e.ExceptionObject as Exception);
        using var messages = new MessageWindow(host.OnEvent);
        using var tray = new TrayIcon(messages.Handle, Path.Combine(AppContext.BaseDirectory, IconFileName), "Live Wallpaper");
        host._tray = tray;
        messages.RawMessageHandler = host.OnRawMessage;
        using var windowEvents = new WindowEventWatcher(messages.RequestCoverageCheck);
        tray.Show();

        var server = new EnginePipeServer(EnginePipe.Name, PipeSecurityFactory.CurrentUserOnly(EnginePipe.Name), host.EnqueueRequest);
        server.Start();

        var exitCode = 0;
        try
        {
            host.Build();
            messages.StartAttachmentChecks(AttachmentCheckIntervalMs);
            messages.StartCoverageChecks(CoverageCheckIntervalMs);
            loop.Run(host.OnFrame);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("engine", "event=fatal", ex);
            exitCode = 3;
        }

        host._stopping = true;
        host.FailPendingRequests();
        server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        host.FailPendingRequests();
        host.Teardown();
        if (DesktopHost.HasTouchedDesktop)
        {
            DesktopRestorer.RestoreDesktop();
        }
        marker.MarkStopped();
        Log.Info("engine", $"event=stop exitCode={exitCode}");
        return exitCode;
    }

    /// <summary>True when the engine holding the mutex is a current one with a working pipe. One with an older protocol is replaced.</summary>
    private static bool CurrentEngineAnswers() =>
        new EngineClient(EnginePipe.Name).SendAsync(new GetStatus(), TakeoverConnectTimeout, CancellationToken.None).GetAwaiter().GetResult() is StatusReport report
        && !EngineProtocol.NeedsReplacement(report.Status);

    private static GpuDevice CreateGpu()
    {
        try
        {
            return GpuDevice.Create();
        }
        catch (SharpGenException ex)
        {
            Log.Error("engine", "event=gpu-hardware-unavailable fallback=warp", ex);
            return GpuDevice.Create(useWarp: true);
        }
    }

    private Task<EngineResponse> EnqueueRequest(EngineRequest request)
    {
        if (_stopping)
        {
            return Task.FromResult<EngineResponse>(new Failed("The engine is shutting down."));
        }
        var pending = new PendingRequest(request, new TaskCompletionSource<EngineResponse>(TaskCreationOptions.RunContinuationsAsynchronously));
        _requests.Enqueue(pending);
        _loop.RequestFrame();
        return pending.Completion.Task;
    }

    private TimeSpan? OnFrame()
    {
        ProcessRequests();
        if (Interlocked.Exchange(ref _lightsPublished, 0) != 0)
        {
            _needsPresent = true;
        }

        var now = _clock.Elapsed.TotalSeconds;
        var animated = !_paused && AnyAnimated();
        if (animated && !_needsPresent && _schedule.IsEarly(now) && _schedule.Due is { } due)
        {
            // Woken early to answer a request: keep the frame grid rather than drawing an extra frame.
            return TimeSpan.FromSeconds(due - now);
        }
        // A frame drawn early for a settings change isn't late, and doesn't count towards the timer's lateness.
        var isScheduledFrame = !_schedule.IsEarly(now);
        var lateMs = _schedule.LatenessMs(now);
        var dt = Math.Clamp(now - _lastFrameSeconds, 0, MaxFrameDeltaSeconds);
        _lastFrameSeconds = now;

        if (!animated && !_needsPresent)
        {
            _schedule.Reset();
            return null;
        }

        var frameStart = Stopwatch.GetTimestamp();
        try
        {
            var time = new FrameTime(dt, now);
            foreach (var wallpaper in _wallpapers)
            {
                if (_covered.Contains(wallpaper.Monitor.Id))
                {
                    continue;
                }
                var size = wallpaper.Monitor.Bounds.Size;
                var drawStart = Stopwatch.GetTimestamp();
                if (animated)
                {
                    wallpaper.Scene.Update(time, size);
                }
                else if (!_paused)
                {
                    wallpaper.Scene.Update(new FrameTime(0, now), size);
                }
                wallpaper.Meter.Gpu?.Begin();
                wallpaper.Scene.Render(wallpaper.Surface.BackBuffer, size);
                wallpaper.Meter.Gpu?.End();
                var presentStart = Stopwatch.GetTimestamp();
                wallpaper.Surface.Present(0);
                wallpaper.Meter.Record(
                    Stopwatch.GetElapsedTime(drawStart, presentStart).TotalMilliseconds,
                    Stopwatch.GetElapsedTime(presentStart).TotalMilliseconds,
                    now);
            }
        }
        catch (SharpGenException ex)
        {
            Log.Error("engine", "event=present-failed action=rebuild", ex);
            Rebuild();
            return null;
        }

        _needsPresent = false;
        _diagnostics.RecordFrame(now);
        if (!animated)
        {
            _schedule.Reset();
            return null;
        }
        if (isScheduledFrame)
        {
            _timerLate.Add(lateMs, now);
        }
        _frameTime.Add(Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds, now);
        if (now - _lastPowerCheckSeconds >= PowerCheckIntervalSeconds)
        {
            _onBattery = PowerStatus.IsOnBattery();
            _lastPowerCheckSeconds = now;
        }
        return _schedule.Next(_clock.Elapsed.TotalSeconds, FramePacer.IntervalFor(_settings.FrameRate, _refreshHz, _onBattery));
    }

    /// <summary>True when a screen the engine is drawing (not covered by a window) has something moving.</summary>
    private bool AnyAnimated()
    {
        foreach (var wallpaper in _wallpapers)
        {
            if (!_covered.Contains(wallpaper.Monitor.Id) && wallpaper.Scene.IsAnimated)
            {
                return true;
            }
        }
        return false;
    }

    private void ProcessRequests()
    {
        while (_requests.TryDequeue(out var pending))
        {
            EngineResponse response;
            try
            {
                response = Handle(pending.Request);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Error("engine", $"event=request-failed type={pending.Request.GetType().Name}", ex);
                response = new Failed("The engine couldn't complete that request.");
            }
            pending.Completion.TrySetResult(response);
        }
    }

    private EngineResponse Handle(EngineRequest request)
    {
        switch (request)
        {
            case ApplyWallpaper apply:
                return ApplyItem(apply.LibraryItemId, apply.MonitorSelector, apply.Scaling);
            case UpdateSnow update:
                if (!update.Snow.IsValid)
                {
                    return new Failed("Snow settings must be between 0 and 100%.");
                }
                foreach (var wallpaper in _wallpapers.Where(w => w.ItemId == update.LibraryItemId))
                {
                    wallpaper.Snow.Apply(update.Snow);
                }
                _needsPresent = true;
                return new Ok();
            case UpdateRain update:
                if (!update.Rain.IsValid)
                {
                    return new Failed("Rain settings must be between 0 and 100%.");
                }
                foreach (var wallpaper in _wallpapers.Where(w => w.ItemId == update.LibraryItemId))
                {
                    wallpaper.Rain.Apply(update.Rain);
                }
                _needsPresent = true;
                return new Ok();
            case UpdateGlass update:
                if (!update.Glass.IsValid)
                {
                    return new Failed("Glass settings must be between 0 and 100%.");
                }
                foreach (var wallpaper in _wallpapers.Where(w => w.ItemId == update.LibraryItemId))
                {
                    wallpaper.Glass.Apply(update.Glass);
                }
                _needsPresent = true;
                return new Ok();
            case UpdateWater update:
                if (!update.Water.IsValid)
                {
                    return new Failed("Water settings must be between 0 and 100%.");
                }
                foreach (var wallpaper in _wallpapers.Where(w => w.ItemId == update.LibraryItemId))
                {
                    wallpaper.Water.Apply(update.Water);
                }
                _needsPresent = true;
                return new Ok();
            case UpdateWind update:
                if (!update.Wind.IsValid)
                {
                    return new Failed("Wind settings must be between 0 and 100%.");
                }
                foreach (var wallpaper in _wallpapers.Where(w => w.ItemId == update.LibraryItemId))
                {
                    wallpaper.Wind.Apply(update.Wind);
                }
                _needsPresent = true;
                return new Ok();
            case UpdateLights update:
                if (!update.Lights.IsValid)
                {
                    return new Failed("Lights settings must be between 0 and 100%.");
                }
                foreach (var wallpaper in _wallpapers.Where(w => w.ItemId == update.LibraryItemId))
                {
                    wallpaper.Lights.Apply(update.Lights);
                }
                if (_lightsDetectors.TryGetValue(update.LibraryItemId, out var lightsDetector))
                {
                    lightsDetector.Apply(update.Lights);
                }
                _needsPresent = true;
                return new Ok();
            case UpdateSparkle update:
                if (!update.Sparkle.IsValid)
                {
                    return new Failed("Sparkle settings must be between 0 and 100%.");
                }
                foreach (var wallpaper in _wallpapers.Where(w => w.ItemId == update.LibraryItemId))
                {
                    wallpaper.Sparkle.Apply(update.Sparkle);
                }
                _needsPresent = true;
                return new Ok();
            case UpdateRegions update:
                if (!EffectRules.IsValid(update.Effect, update.Regions))
                {
                    return new Failed("Those regions aren't valid.");
                }
                foreach (var wallpaper in _wallpapers.Where(w => w.ItemId == update.LibraryItemId))
                {
                    wallpaper.Scene.SetRegions(update.Effect, update.Regions);
                }
                if (update.Effect == EffectKind.Lights && _lightsDetectors.TryGetValue(update.LibraryItemId, out var regionsDetector))
                {
                    regionsDetector.SetRegions(update.Regions);
                }
                _needsPresent = true;
                return new Ok();
            case SetPaused pause:
                _paused = pause.Paused;
                _needsPresent = true;
                return new Ok();
            case SetPreferences prefs:
                _settings = _settings with
                {
                    FrameRate = prefs.FrameRate,
                    DefaultScaling = prefs.DefaultScaling,
                    KeepRunningWhenAppCloses = prefs.KeepRunningWhenAppCloses,
                    CheckForUpdatesOnOpen = prefs.CheckForUpdatesOnOpen,
                    SkipTestBuilds = prefs.SkipTestBuilds,
                };
                _store.Save(_settings);
                return new Ok();
            case GetStatus:
                return new StatusReport(BuildStatus());
            case Reload:
                Rebuild();
                return new Ok();
            case Shutdown:
                Log.Info("engine", "event=shutdown-requested");
                _loop.Stop();
                return new Ok();
            default:
                return new Failed("Unknown request.");
        }
    }

    private EngineResponse ApplyItem(Guid itemId, string selector, WallpaperScaling scaling)
    {
        if (_library.LoadReadOnly().All(i => i.Id != itemId))
        {
            return new Failed("That image is no longer in the library.");
        }
        var monitorIds = MonitorEnumerator.Enumerate().Select(m => m.Id).ToList();
        var next = MonitorAssignments.Apply(_settings.Monitors, monitorIds, itemId, selector, scaling);
        if (next is null)
        {
            return new Failed("That monitor isn't connected.");
        }
        _settings = _settings with { Monitors = next };
        _store.Save(_settings);
        Rebuild();

        var targets = string.Equals(selector, MonitorAssignments.AllMonitors, StringComparison.OrdinalIgnoreCase)
            ? monitorIds
            : monitorIds.Where(id => string.Equals(id, selector, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!targets.Any(id => _wallpapers.Any(w => w.Monitor.Id == id && w.ItemId == itemId)))
        {
            return new Failed($"Saved, but it couldn't be shown on your desktop. {_problem ?? "The details are in the engine log."}");
        }
        return new Ok();
    }

    private EngineStatus BuildStatus()
    {
        var (privateBytes, cpu) = _diagnostics.SampleProcess();
        var now = _clock.Elapsed.TotalSeconds;
        var monitors = MonitorEnumerator.Enumerate()
            .Select(m =>
            {
                var assignment = _settings.Monitors.FirstOrDefault(a => string.Equals(a.MonitorId, m.Id, StringComparison.OrdinalIgnoreCase));
                var shown = _wallpapers.FirstOrDefault(w => w.Monitor.Id == m.Id);
                var isCovered = shown is not null && _covered.Contains(m.Id);
                return new MonitorStatus(m.Id, m.DeviceName, m.Bounds.Width, m.Bounds.Height, m.IsPrimary,
                    assignment?.LibraryItemId, assignment?.Scaling, shown is not null,
                    isCovered, isCovered ? null : shown?.Meter.Timings(now));
            })
            .ToList();
        var particles = _wallpapers.Sum(w => w.Scene.ActiveParticles);
        var timings = _timerLate.Average(now) is { } late && _timerLate.Peak(now) is { } latePeak && _frameTime.Average(now) is { } frame
            ? new FrameTimings(Math.Round(late, 2), Math.Round(latePeak, 2), Math.Round(frame, 2))
            : null;
        return new EngineStatus(_paused, _diagnostics.Fps(now), privateBytes, cpu, particles, monitors, _settings, _problem,
            EngineProtocol.Current, timings);
    }

    private bool OnRawMessage(uint msg, nuint wParam, nint lParam)
    {
        if (msg != TrayIcon.CallbackMessage || _tray is null)
        {
            return false;
        }
        IReadOnlyList<(Guid Id, string Name)> Recent() => _library.LoadReadOnly()
            .OrderByDescending(i => i.ImportedAt)
            .Take(RecentItemCount)
            .Select(i => (i.Id, i.DisplayName))
            .ToList();
        switch (_tray.HandleCallback(lParam, _paused, Recent, out var recentId))
        {
            case TrayCommand.OpenApp:
                LaunchApp(string.Empty);
                break;
            case TrayCommand.OpenSettings:
                LaunchApp("--page settings");
                break;
            case TrayCommand.PauseResume:
                _paused = !_paused;
                _needsPresent = true;
                _loop.RequestFrame();
                break;
            case TrayCommand.ApplyRecent:
                ApplyItem(recentId, MonitorAssignments.AllMonitors, _settings.DefaultScaling);
                _loop.RequestFrame();
                break;
            case TrayCommand.Exit:
                Log.Info("engine", "event=exit-from-tray");
                AppSignals.RequestAppExit();
                _loop.Stop();
                break;
        }
        return true;
    }

    private static void LaunchApp(string arguments)
    {
        var path = Path.Combine(AppContext.BaseDirectory, AppExeName);
        if (!File.Exists(path))
        {
            Log.Error("engine", "event=app-missing");
            return;
        }
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error("engine", "event=app-launch-failed", ex);
        }
    }

    private void OnCrash(Exception? ex)
    {
        Log.Error("engine", "event=crash", ex);
        try
        {
            if (Environment.CurrentManagedThreadId == _uiThreadId)
            {
                Teardown();
            }
            DesktopRestorer.RestoreDesktop();
        }
        catch (Exception cleanupError)
        {
            Log.Error("engine", "event=crash-cleanup-failed", cleanupError);
        }
    }

    private void OnEvent(MessageWindowEvent e)
    {
        switch (e)
        {
            case MessageWindowEvent.ExplorerRestarted:
                _tray?.Show();
                Log.Info("engine", $"event=rebuild reason={e}");
                Rebuild();
                break;
            case MessageWindowEvent.DisplayChanged:
                Log.Info("engine", $"event=rebuild reason={e}");
                Rebuild();
                break;
            case MessageWindowEvent.AttachmentCheckDue:
                var lost = _wallpapers.Any(w => !DesktopHost.IsStillAttached(w.Window.Handle, _plan, w.Monitor.Bounds));
                if (_retry.ShouldRebuildOnCheck(lost))
                {
                    Log.Info("engine", $"event=reattach windowLost={lost}");
                    Rebuild();
                }
                break;
            case MessageWindowEvent.CoverageCheckDue:
                CheckCoverage();
                break;
            case MessageWindowEvent.CloseRequested:
                Log.Info("engine", "event=close-requested");
                _loop.Stop();
                break;
        }
    }

    /// <summary>
    /// Stops drawing each screen whose wallpaper a maximized or full-screen window hides, and resumes the moment it shows
    /// again. Cheap: one pass over the visible top-level windows.
    /// </summary>
    private void CheckCoverage()
    {
        if (_wallpapers.Count == 0)
        {
            _covered.Clear();
            return;
        }
        var windows = TopLevelWindows.EnumerateVisible();
        var revealed = false;
        foreach (var wallpaper in _wallpapers)
        {
            var id = wallpaper.Monitor.Id;
            if (ScreenCoverage.IsCovered(wallpaper.Monitor.WorkArea, windows))
            {
                if (_covered.Add(id))
                {
                    Log.Info("engine", $"event=screen-covered monitor=\"{wallpaper.Monitor.DeviceName}\"");
                }
            }
            else if (_covered.Remove(id))
            {
                Log.Info("engine", $"event=screen-revealed monitor=\"{wallpaper.Monitor.DeviceName}\"");
                revealed = true;
            }
        }
        if (revealed)
        {
            // Redraw at once, even when nothing animates, so the screen never shows a stale frame.
            _needsPresent = true;
            _loop.RequestFrame();
        }
    }

    private void Rebuild()
    {
        var previouslyShown = _wallpapers.Select(w => w.Monitor.Id).ToList();
        Teardown();
        Build();
        if (previouslyShown.Any(id => _wallpapers.All(w => w.Monitor.Id != id)))
        {
            DesktopRestorer.RestoreDesktop();
        }
        _loop.RequestFrame();
    }

    private void Build()
    {
        var load = _store.Load();
        if (load.Outcome == SettingsLoadOutcome.CorruptReplaced)
        {
            Log.Error("engine", $"event=settings-corrupt backup=\"{Path.GetFileName(load.BackupPath)}\"");
        }
        _settings = load.Settings;
        _problem = null;

        var library = _library.LoadReadOnly();
        var pruned = _settings.Monitors.Where(a => library.Any(i => i.Id == a.LibraryItemId)).ToList();
        if (pruned.Count != _settings.Monitors.Count)
        {
            _settings = _settings with { Monitors = pruned };
            _store.Save(_settings);
            Log.Info("engine", $"event=pruned-assignments removed={load.Settings.Monitors.Count - pruned.Count}");
        }

        var monitors = MonitorEnumerator.Enumerate();
        _refreshHz = monitors.FirstOrDefault(m => m.IsPrimary)?.RefreshHz ?? 60;
        var prepared = PrepareImages(monitors, _settings.Monitors, library);
        if (prepared.Count == 0)
        {
            Log.Info("engine", $"event=nothing-to-show assignments={_settings.Monitors.Count}");
            _retry.RecordBuild(BuildOutcome.NothingToShow);
            return;
        }

        _plan = DesktopHost.Prepare();
        if (_plan is DesktopAttachPlan.Unsupported unsupported)
        {
            foreach (var image in prepared)
            {
                image.Texture.Dispose();
            }
            _problem = $"Live Wallpaper couldn't attach to your desktop. {unsupported.Reason}";
            Log.Error("engine", $"event=attach-unsupported reason=\"{unsupported.Reason}\"");
            _retry.RecordBuild(BuildOutcome.AttachFailed);
            return;
        }

        foreach (var image in prepared)
        {
            AttachAndShow(image);
        }
        StartLightsDetection(library);
        CheckCoverage();
        _needsPresent = true;
        _retry.RecordBuild(_wallpapers.Count > 0 ? BuildOutcome.Shown : BuildOutcome.AttachFailed);
        Log.Info("engine", $"event=built wallpapers={_wallpapers.Count} prepared={prepared.Count}");
    }

    private List<PreparedImage> PrepareImages(IReadOnlyList<MonitorInfo> monitors, IReadOnlyList<MonitorAssignment> assignments, IReadOnlyList<LibraryItem> library)
    {
        var prepared = new List<PreparedImage>();
        foreach (var monitor in monitors)
        {
            var assignment = assignments.FirstOrDefault(a => string.Equals(a.MonitorId, monitor.Id, StringComparison.OrdinalIgnoreCase));
            if (assignment is null)
            {
                continue;
            }
            var item = library.FirstOrDefault(i => i.Id == assignment.LibraryItemId);
            if (item is null)
            {
                Log.Info("engine", $"event=monitor-skipped reason=library-item-missing monitor=\"{monitor.DeviceName}\"");
                continue;
            }
            try
            {
                var target = monitor.Bounds.Size;
                var imagePath = _library.ImagePath(item);
                var imageSize = WicImageLoader.ReadSize(imagePath);
                var crop = ScalingMath.ComputeSourceCrop(imageSize, target, assignment.Scaling);
                var image = WicImageLoader.Load(imagePath, crop, ScalingMath.ComputeDecodeSize(imageSize, target, assignment.Scaling));
                var texture = _gpu.CreateImageTexture(image);
                prepared.Add(new PreparedImage(monitor, item, texture,
                    ScalingMath.ComputeDestination(crop.Size, target, assignment.Scaling),
                    ScalingMath.ComputeDestination(imageSize, target, assignment.Scaling)));
                Log.Info("engine", $"event=decoded monitor=\"{monitor.DeviceName}\" image={imageSize.Width}x{imageSize.Height} decoded={image.Width}x{image.Height} scaling={assignment.Scaling}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Error("engine", $"event=monitor-skipped stage=decode monitor=\"{monitor.DeviceName}\"", ex);
            }
        }
        return prepared;
    }

    private void AttachAndShow(PreparedImage image)
    {
        WallpaperWindow? window = null;
        WallpaperSurface? surface = null;
        WallpaperScene? scene = null;
        try
        {
            var target = image.Monitor.Bounds.Size;
            scene = new WallpaperScene(_gpu, _background, image.Texture, image.Destination, image.ImageBounds);
            var seed = Seed(image.Monitor.Id);
            var snow = new SnowEffect(_gpu, seed);
            scene.Effects.Add(snow);
            snow.Apply(image.Item.Snow);
            scene.SetRegions(EffectKind.Snow, image.Item.Regions);
            var rain = new RainEffect(_gpu, seed ^ 0x9e3779b9);
            scene.Effects.Add(rain);
            rain.Apply(image.Item.Rain.Settings);
            scene.SetRegions(EffectKind.Rain, image.Item.Rain.Regions);
            var glass = new GlassEffect(_gpu);
            scene.Effects.Add(glass);
            glass.Apply(image.Item.Glass.Settings);
            scene.SetRegions(EffectKind.Glass, image.Item.Glass.Regions);
            var water = new WaterEffect(_gpu);
            scene.Effects.Add(water);
            water.Apply(image.Item.Water.Settings);
            scene.SetRegions(EffectKind.Water, image.Item.Water.Regions);
            var wind = new WindEffect(_gpu, seed ^ 0x85ebca6b);
            scene.Effects.Add(wind);
            wind.Apply(image.Item.Wind.Settings);
            scene.SetRegions(EffectKind.Wind, image.Item.Wind.Regions);
            var lights = new LightsEffect(_gpu, seed ^ 0xc2b2ae35);
            scene.Effects.Add(lights);
            lights.Apply(image.Item.Lights.Settings);
            scene.SetRegions(EffectKind.Lights, image.Item.Lights.Regions);
            var sparkle = new SparkleEffect(_gpu, seed ^ 0x27d4eb2f);
            scene.Effects.Add(sparkle);
            sparkle.Apply(image.Item.Sparkle.Settings);
            scene.SetRegions(EffectKind.Sparkle, image.Item.Sparkle.Regions);

            window = WallpaperWindow.Create();
            DesktopHost.Attach(window.Handle, _plan, image.Monitor.Bounds);
            surface = new WallpaperSurface(_gpu, window.Handle, target, useFlipModel: !DesktopHost.UsesLayeredWindow(_plan));
            window.ShowWithoutActivating();
            scene.Update(new FrameTime(0, _clock.Elapsed.TotalSeconds), target);
            scene.Render(surface.BackBuffer, target);
            surface.Present(0);
            _wallpapers.Add(new ActiveWallpaper(image.Monitor, image.Item.Id, window, surface, scene, new ScreenMeter(_gpu), snow, rain, glass, water, wind, lights, sparkle));
            Log.Info("engine", $"event=shown monitor=\"{image.Monitor.DeviceName}\" size={target.Width}x{target.Height} flip={surface.UsesFlipModel}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("engine", $"event=monitor-skipped stage=attach monitor=\"{image.Monitor.DeviceName}\"", ex);
            surface?.Dispose();
            if (scene is null)
            {
                image.Texture.Dispose();
            }
            else
            {
                scene.Dispose();
            }
            window?.Dispose();
        }
    }

    /// <summary>
    /// One detector per library item on screen, shared by every monitor showing it. Bulbs found before the rebuild for the
    /// same photo, regions and Sensitivity are shown at once. Otherwise the first detection starts here, on a worker, so
    /// building never waits on it; the bulbs appear when it finishes.
    /// </summary>
    private void StartLightsDetection(IReadOnlyList<LibraryItem> library)
    {
        var used = new HashSet<LightsKey>();
        foreach (var shown in _wallpapers.GroupBy(w => w.ItemId))
        {
            var item = library.FirstOrDefault(i => i.Id == shown.Key);
            if (item is null)
            {
                continue;
            }
            var targets = shown.Select(w => w.Lights).ToList();
            var key = new LightsKey(_library.ImagePath(item), item.Lights.Regions, item.Lights.Settings.SensitivityPct);
            used.Add(key);
            var known = _lightsFound.GetValueOrDefault(key);
            _lightsDetectors.Add(item.Id, new LightsDetector(item.Id, key.ImagePath, item.Lights, targets, known, OnLightsPublished, TimeProvider.System));
        }
        foreach (var stale in _lightsFound.Keys.Where(k => !used.Contains(k)).ToList())
        {
            _lightsFound.Remove(stale);
        }
    }

    /// <summary>Called on a detection worker. The render loop may be idle, so wake it to present the new bulbs.</summary>
    private void OnLightsPublished()
    {
        Interlocked.Exchange(ref _lightsPublished, 1);
        _loop.RequestFrame();
    }

    private void Teardown()
    {
        // Detectors first: once disposed they never publish, so no worker touches an effect after it's disposed. Their
        // last bulbs are kept for the next build.
        foreach (var detector in _lightsDetectors.Values)
        {
            detector.Dispose();
            if (detector.Latest is { } latest)
            {
                _lightsFound[latest.Key] = latest.List;
            }
        }
        _lightsDetectors.Clear();
        foreach (var wallpaper in _wallpapers)
        {
            wallpaper.Meter.Dispose();
            wallpaper.Surface.Dispose();
            wallpaper.Scene.Dispose();
            wallpaper.Window.Dispose();
        }
        _wallpapers.Clear();
        _covered.Clear();
        _gpu.Context.ClearState();
        _gpu.Context.Flush();
    }

    private void FailPendingRequests()
    {
        while (_requests.TryDequeue(out var pending))
        {
            pending.Completion.TrySetResult(new Failed("The engine is shutting down."));
        }
    }

    private static uint Seed(string monitorId)
    {
        var hash = 2166136261u;
        foreach (var c in monitorId)
        {
            hash = unchecked((hash ^ c) * 16777619u);
        }
        return hash;
    }

    private sealed record PendingRequest(EngineRequest Request, TaskCompletionSource<EngineResponse> Completion);

    private sealed record PreparedImage(MonitorInfo Monitor, LibraryItem Item, ID3D11ShaderResourceView Texture, RectangleF Destination, RectangleF ImageBounds);

    private sealed record ActiveWallpaper(MonitorInfo Monitor, Guid ItemId, WallpaperWindow Window, WallpaperSurface Surface, WallpaperScene Scene, ScreenMeter Meter,
        SnowEffect Snow, RainEffect Rain, GlassEffect Glass, WaterEffect Water, WindEffect Wind, LightsEffect Lights, SparkleEffect Sparkle);
}
