using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LiveWallpaper.App.Preview;
using LiveWallpaper.App.Services;
using LiveWallpaper.Core.Diagnostics;
using LiveWallpaper.Core.Geometry;
using LiveWallpaper.Core.Ipc;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Regions.Wand;
using LiveWallpaper.Media;
using LiveWallpaper.Windows;

namespace LiveWallpaper.App.Views;

public partial class EditorView : UserControl
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LiveUpdateInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan FeatherCommitDelay = TimeSpan.FromMilliseconds(400);
    // About one preview frame: the tint is copied for the render thread at most this often while a stroke grows.
    private static readonly TimeSpan WandTintInterval = TimeSpan.FromMilliseconds(16);

    private readonly MainWindow _window;
    private readonly EngineConnection _engine;
    private readonly LibraryService _library;
    private readonly DispatcherTimer _saveTimer = new() { Interval = SaveDelay };
    private readonly UpdateCoalescer<SnowSettings> _liveSnow;
    private readonly UpdateCoalescer<RainSettings> _liveRain;
    private readonly UpdateCoalescer<GlassSettings> _liveGlass;
    private readonly UpdateCoalescer<WaterSettings> _liveWater;
    private readonly UpdateCoalescer<WindSettings> _liveWind;
    private readonly UpdateCoalescer<LightsSettings> _liveLights;
    private readonly UpdateCoalescer<SparkleSettings> _liveSparkle;
    private readonly Dictionary<EffectKind, UpdateCoalescer<RegionSet>> _liveRegions = [];
    private readonly DispatcherTimer _featherCommit = new() { Interval = FeatherCommitDelay };
    private readonly DispatcherTimer _wandTintTimer = new(DispatcherPriority.Render) { Interval = WandTintInterval };
    private readonly Dictionary<EffectKind, RegionEditor> _editors = [];
    private readonly WandTool _wand = new();
    private readonly double _aspect;
    private readonly System.Drawing.Size _monitorSize;
    private readonly System.Drawing.Size _renderSize;
    private PreviewCamera _camera;
    private LibraryItem _item;
    private EffectKind _activeTab = EffectKind.Snow;
    private bool _loading = true;
    private bool _syncingRegions;
    private bool _isSpaceSwallowed;
    // The bulb count of the preview's latest Lights detection; null until the first one finishes.
    private int? _lightsFound;
    // How the editors map the preview's pixels onto the image, and the part of the photo the desktop shows; null until the preview has a size.
    private RegionView? _regionView;
    private NormalizedRect? _desktopVisible;
    private WandPhoto _wandPhoto = WandPhoto.Decoding;
    private string? _wandImagePath;
    private CancellationTokenSource? _wandDecode;
    private PointerOwner _pointerOwner = PointerOwner.None;
    private bool _wasWandOn;
    private bool _syncingWand;
    // The live grab the preview's tint was last copied from, so an unchanged grab isn't copied again.
    private PixelMask? _tintSource;
    private int _tintCount;
    private bool _tintIsRemove;
    private bool _isTintShown;
    // What the wand controls last showed, so a brush sample that changes none of it doesn't re-sync them.
    private (bool IsOn, bool IsAvailable, double TolerancePct) _wandShown;
    // The wand message StatusText shows, so clearing it never wipes another message.
    private string? _wandStatus;

    /// <summary>Where the magic wand's copy of the photo is.</summary>
    private enum WandPhoto
    {
        Decoding,
        Ready,
        Failed,
    }

    /// <summary>Who the held left button's press went to; its moves and release go there too.</summary>
    private enum PointerOwner
    {
        None,
        Editor,
        Wand,
    }

    public EditorView(MainWindow window, EngineConnection engine, LibraryService library, LibraryItem item)
    {
        InitializeComponent();
        _window = window;
        _engine = engine;
        _library = library;
        _item = item;
        var primary = MonitorEnumerator.Enumerate().FirstOrDefault(m => m.IsPrimary);
        _monitorSize = primary is null || primary.Bounds.Width <= 0 || primary.Bounds.Height <= 0
            ? new System.Drawing.Size(1920, 1080)
            : primary.Bounds.Size;
        _aspect = _monitorSize.Width / (double)_monitorSize.Height;
        // The preview draws the desktop at its own resolution; the camera picks the part of it on screen.
        _renderSize = PreviewCamera.RenderSizeFor(_monitorSize);
        _camera = PreviewCamera.Fit(_renderSize, Preview.PixelSize);
        _liveSnow = new UpdateCoalescer<SnowSettings>(snow => _engine.SendAsync(new UpdateSnow(_item.Id, snow), CancellationToken.None), LiveUpdateInterval);
        _liveRain = new UpdateCoalescer<RainSettings>(rain => _engine.SendAsync(new UpdateRain(_item.Id, rain), CancellationToken.None), LiveUpdateInterval);
        _liveGlass = new UpdateCoalescer<GlassSettings>(glass => _engine.SendAsync(new UpdateGlass(_item.Id, glass), CancellationToken.None), LiveUpdateInterval);
        _liveWater = new UpdateCoalescer<WaterSettings>(water => _engine.SendAsync(new UpdateWater(_item.Id, water), CancellationToken.None), LiveUpdateInterval);
        _liveWind = new UpdateCoalescer<WindSettings>(wind => _engine.SendAsync(new UpdateWind(_item.Id, wind), CancellationToken.None), LiveUpdateInterval);
        _liveLights = new UpdateCoalescer<LightsSettings>(lights => _engine.SendAsync(new UpdateLights(_item.Id, lights), CancellationToken.None), LiveUpdateInterval);
        _liveSparkle = new UpdateCoalescer<SparkleSettings>(sparkle => _engine.SendAsync(new UpdateSparkle(_item.Id, sparkle), CancellationToken.None), LiveUpdateInterval);
        _saveTimer.Tick += (_, _) => Save();
        // The flow arrows are clamped in the source image's own proportions.
        var imageAspect = item.PixelWidth > 0 && item.PixelHeight > 0 ? item.PixelWidth / (double)item.PixelHeight : 1;
        foreach (var kind in Enum.GetValues<EffectKind>())
        {
            var editor = new RegionEditor(RegionsOf(item, kind), ModeOf(kind), imageAspect, EffectRules.DefaultFlowFor(kind, imageAspect));
            editor.Changed += (_, _) => OnRegionsChanged(kind);
            _editors[kind] = editor;
            // One coalescer per effect, so a change to one effect's regions never replaces another's pending update.
            _liveRegions[kind] = new UpdateCoalescer<RegionSet>(
                regions => _engine.SendAsync(new UpdateRegions(_item.Id, kind, regions), CancellationToken.None), LiveUpdateInterval);
        }
        _featherCommit.Tick += (_, _) => CommitFeather();
        _wandTintTimer.Tick += (_, _) => PushWandTint();
        _wand.Changed += (_, _) => OnWandChanged();
        Preview.PointerInput += OnPreviewPointer;
        Preview.PixelSizeChanged += (_, _) => ShowCamera(_camera.Resize(Preview.PixelSize), force: true);
        Preview.ZoomRequested += (_, e) => ShowCamera(_camera.ZoomAt(e.ViewPoint, e.Factor));
        Preview.PanRequested += (_, e) => ShowCamera(_camera.Pan(e.Delta));
        Preview.LightsFound += (_, e) =>
        {
            _lightsFound = e.Count;
            UpdateLightsFound();
        };
        // Focus the editor on open so the Ctrl zoom shortcuts work before anything is clicked.
        Loaded += (_, _) => Focus();
        // Focus leaves the editor when the window deactivates, so a swallowed Space's release may never arrive here.
        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (e.NewValue is false)
            {
                _isSpaceSwallowed = false;
            }
        };
        ApplyPanel.Closed += (_, _) =>
        {
            Overlay.Visibility = Visibility.Collapsed;
            Preview.Visibility = Visibility.Visible;
        };

        Heading.Text = item.DisplayName;
        SnowEnabled.IsChecked = item.Snow.Enabled;
        SnowDensity.Value = item.Snow.DensityPct;
        SnowSpeed.Value = item.Snow.SpeedPct;
        SnowWind.Value = item.Snow.WindPct;
        SnowFlakeSize.Value = item.Snow.SizePct;
        MotionBlur.IsChecked = item.Snow.MotionBlur;
        var rain = item.Rain.Settings;
        RainEnabled.IsChecked = rain.Enabled;
        RainDensity.Value = rain.DensityPct;
        RainSpeed.Value = rain.SpeedPct;
        RainWind.Value = rain.WindPct;
        RainLength.Value = rain.LengthPct;
        RainBrightness.Value = rain.BrightnessPct;
        var glass = item.Glass.Settings;
        GlassEnabled.IsChecked = glass.Enabled;
        GlassDrops.Value = glass.DropsPct;
        GlassDropSize.Value = glass.DropSizePct;
        GlassSliding.Value = glass.SlidingPct;
        GlassFog.Value = glass.FogPct;
        var water = item.Water.Settings;
        WaterEnabled.IsChecked = water.Enabled;
        WaterStretch.Value = water.StretchPct;
        WaterFoam.Value = water.FoamPct;
        WaterMist.Value = water.MistPct;
        var wind = item.Wind.Settings;
        WindEnabled.IsChecked = wind.Enabled;
        WindSway.Value = wind.SwayPct;
        WindGusts.Value = wind.GustsPct;
        WindFlutter.Value = wind.FlutterPct;
        var lights = item.Lights.Settings;
        LightsEnabled.IsChecked = lights.Enabled;
        LightsHowOften.Value = lights.HowOftenPct;
        LightsIntensity.Value = lights.IntensityPct;
        LightsSensitivity.Value = lights.SensitivityPct;
        var sparkle = item.Sparkle.Settings;
        SparkleEnabled.IsChecked = sparkle.Enabled;
        SparkleAmount.Value = sparkle.AmountPct;
        SparkleBrightness.Value = sparkle.BrightnessPct;
        var scaling = window.LastStatus?.Settings.DefaultScaling ?? WallpaperScaling.Fill;
        SelectScaling(scaling);
        Preview.SetFrameRate(window.LastStatus?.Settings.FrameRate ?? FrameRateMode.Fps60);
        Preview.SetSnow(item.Snow);
        Preview.SetRain(rain);
        Preview.SetGlass(glass);
        Preview.SetWater(water);
        Preview.SetWind(wind);
        Preview.SetLights(lights);
        Preview.SetSparkle(sparkle);
        foreach (var kind in Enum.GetValues<EffectKind>())
        {
            Preview.SetRegions(kind, RegionsOf(item, kind));
        }
        Preview.SetImage(library.ImagePath(item), scaling, _monitorSize);
        _ = LoadWandImageAsync(library.ImagePath(item));
        _loading = false;
        UpdateLabels();
        UpdateTabDots();
        UpdateLightsFound();
        ShowTabLayout();
        ShowCamera(_camera, force: true);
        SyncRegionControls();
    }

    public void Close()
    {
        if (_saveTimer.IsEnabled)
        {
            Save();
        }
        _saveTimer.Stop();
        _featherCommit.Stop();
        _wandTintTimer.Stop();
        // Drops the wand's copy of the photo, and a decode still running never hands one back.
        _wandDecode?.Cancel();
        _wandDecode?.Dispose();
        _wandDecode = null;
        _wandImagePath = null;
        _wand.SetImage(null);
        Preview.Dispose();
    }

    private bool IsOnDesktop => _window.LastStatus?.Monitors.Any(m => m.IsShown && m.LibraryItemId == _item.Id) == true;

    private RegionEditor ActiveEditor => _editors[_activeTab];

    private static RegionEditMode ModeOf(EffectKind kind) => kind switch
    {
        EffectKind.Snow or EffectKind.Rain or EffectKind.Lights or EffectKind.Sparkle => RegionEditMode.Free,
        EffectKind.Glass => RegionEditMode.Plane,
        EffectKind.Water or EffectKind.Wind => RegionEditMode.Flow,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown effect."),
    };

    private static RegionSet RegionsOf(LibraryItem item, EffectKind kind) => kind switch
    {
        EffectKind.Snow => item.Regions,
        EffectKind.Rain => item.Rain.Regions,
        EffectKind.Glass => item.Glass.Regions,
        EffectKind.Water => item.Water.Regions,
        EffectKind.Wind => item.Wind.Regions,
        EffectKind.Lights => item.Lights.Regions,
        EffectKind.Sparkle => item.Sparkle.Regions,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown effect."),
    };

    private static LibraryItem WithRegions(LibraryItem item, EffectKind kind, RegionSet regions) => kind switch
    {
        EffectKind.Snow => item with { Regions = regions },
        EffectKind.Rain => item with { Rain = item.Rain with { Regions = regions } },
        EffectKind.Glass => item with { Glass = item.Glass with { Regions = regions } },
        EffectKind.Water => item with { Water = item.Water with { Regions = regions } },
        EffectKind.Wind => item with { Wind = item.Wind with { Regions = regions } },
        EffectKind.Lights => item with { Lights = item.Lights with { Regions = regions } },
        EffectKind.Sparkle => item with { Sparkle = item.Sparkle with { Regions = regions } },
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown effect."),
    };

    private SnowSettings CurrentSnow() => new(
        SnowEnabled.IsChecked == true,
        Math.Round(SnowDensity.Value),
        Math.Round(SnowSpeed.Value),
        Math.Round(SnowWind.Value),
        Math.Round(SnowFlakeSize.Value),
        MotionBlur.IsChecked == true);

    private RainSettings CurrentRain() => new(
        RainEnabled.IsChecked == true,
        Math.Round(RainDensity.Value),
        Math.Round(RainSpeed.Value),
        Math.Round(RainWind.Value),
        Math.Round(RainLength.Value),
        Math.Round(RainBrightness.Value));

    private GlassSettings CurrentGlass() => new(
        GlassEnabled.IsChecked == true,
        Math.Round(GlassDrops.Value),
        Math.Round(GlassDropSize.Value),
        Math.Round(GlassSliding.Value),
        Math.Round(GlassFog.Value));

    private WaterSettings CurrentWater() => new(
        WaterEnabled.IsChecked == true,
        Math.Round(WaterStretch.Value),
        Math.Round(WaterFoam.Value),
        Math.Round(WaterMist.Value));

    private WindSettings CurrentWind() => new(
        WindEnabled.IsChecked == true,
        Math.Round(WindSway.Value),
        Math.Round(WindGusts.Value),
        Math.Round(WindFlutter.Value));

    private LightsSettings CurrentLights() => new(
        LightsEnabled.IsChecked == true,
        Math.Round(LightsHowOften.Value),
        Math.Round(LightsIntensity.Value),
        Math.Round(LightsSensitivity.Value));

    private SparkleSettings CurrentSparkle() => new(
        SparkleEnabled.IsChecked == true,
        Math.Round(SparkleAmount.Value),
        Math.Round(SparkleBrightness.Value));

    private void OnSnowSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => OnSnowChanged(sender, e);

    private void OnRainSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => OnRainChanged(sender, e);

    private void OnGlassSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => OnGlassChanged(sender, e);

    private void OnWaterSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => OnWaterChanged(sender, e);

    private void OnWindSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => OnWindChanged(sender, e);

    private void OnLightsSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => OnLightsChanged(sender, e);

    private void OnSparkleSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => OnSparkleChanged(sender, e);

    private void OnSnowChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var snow = CurrentSnow();
        Preview.SetSnow(snow);
        _item = _item with { Snow = snow };
        OnSettingsChanged();
        if (IsOnDesktop)
        {
            _liveSnow.Post(snow);
        }
    }

    private void OnRainChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var rain = CurrentRain();
        Preview.SetRain(rain);
        _item = _item with { Rain = _item.Rain with { Settings = rain } };
        OnSettingsChanged();
        if (IsOnDesktop)
        {
            _liveRain.Post(rain);
        }
    }

    private void OnGlassChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var glass = CurrentGlass();
        Preview.SetGlass(glass);
        _item = _item with { Glass = _item.Glass with { Settings = glass } };
        OnSettingsChanged();
        if (IsOnDesktop)
        {
            _liveGlass.Post(glass);
        }
    }

    private void OnWaterChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var water = CurrentWater();
        Preview.SetWater(water);
        _item = _item with { Water = _item.Water with { Settings = water } };
        OnSettingsChanged();
        if (IsOnDesktop)
        {
            _liveWater.Post(water);
        }
    }

    private void OnWindChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var wind = CurrentWind();
        Preview.SetWind(wind);
        _item = _item with { Wind = _item.Wind with { Settings = wind } };
        OnSettingsChanged();
        if (IsOnDesktop)
        {
            _liveWind.Post(wind);
        }
    }

    private void OnLightsChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var lights = CurrentLights();
        Preview.SetLights(lights);
        _item = _item with { Lights = _item.Lights with { Settings = lights } };
        OnSettingsChanged();
        UpdateLightsFound();
        if (IsOnDesktop)
        {
            _liveLights.Post(lights);
        }
    }

    private void OnSparkleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var sparkle = CurrentSparkle();
        Preview.SetSparkle(sparkle);
        _item = _item with { Sparkle = _item.Sparkle with { Settings = sparkle } };
        OnSettingsChanged();
        if (IsOnDesktop)
        {
            _liveSparkle.Post(sparkle);
        }
    }

    private void OnSettingsChanged()
    {
        UpdateLabels();
        UpdateTabDots();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnTabChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: EffectKind kind } || kind == _activeTab)
        {
            return;
        }
        CommitFeather();
        _wand.TurnOff();
        _pointerOwner = PointerOwner.None;
        var previous = ActiveEditor;
        _activeTab = kind;
        // Ends a drag in progress on the tab being left; its regions stay as they were before the drag.
        previous.SetEnabled(false);
        previous.SetEnabled(ShowOutlines.IsChecked == true);
        ShowTabLayout();
        Preview.SetOverlay(ActiveEditor.Overlay(), (float)DpiScale);
        SyncRegionControls();
    }

    private void ShowTabLayout()
    {
        SnowPanel.Visibility = _activeTab == EffectKind.Snow ? Visibility.Visible : Visibility.Collapsed;
        RainPanel.Visibility = _activeTab == EffectKind.Rain ? Visibility.Visible : Visibility.Collapsed;
        GlassPanel.Visibility = _activeTab == EffectKind.Glass ? Visibility.Visible : Visibility.Collapsed;
        WaterPanel.Visibility = _activeTab == EffectKind.Water ? Visibility.Visible : Visibility.Collapsed;
        WindPanel.Visibility = _activeTab == EffectKind.Wind ? Visibility.Visible : Visibility.Collapsed;
        LightsPanel.Visibility = _activeTab == EffectKind.Lights ? Visibility.Visible : Visibility.Collapsed;
        SparklePanel.Visibility = _activeTab == EffectKind.Sparkle ? Visibility.Visible : Visibility.Collapsed;
        var copy = RegionCopy.For(_activeTab);
        RegionsHelp.Text = copy.Help;
        AddRegionButton.Content = copy.Add;
        DeleteRegionButton.Content = copy.Delete;
        InvertRow.Visibility = copy.Invert is null ? Visibility.Collapsed : Visibility.Visible;
        InvertLabel.Text = copy.Invert ?? string.Empty;
        _wand.SetMode(ModeOf(_activeTab));
        SyncWandControls();
    }

    private void UpdateTabDots()
    {
        SnowDot.Visibility = SnowEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RainDot.Visibility = RainEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        GlassDot.Visibility = GlassEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WaterDot.Visibility = WaterEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WindDot.Visibility = WindEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LightsDot.Visibility = LightsEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SparkleDot.Visibility = SparkleEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Shows how many bulbs the preview's latest detection found. Hidden while Lights is off or has no regions (nothing is
    /// detected then), and until the first detection finishes.
    /// </summary>
    private void UpdateLightsFound()
    {
        if (LightsEnabled.IsChecked != true || _item.Lights.Regions.Regions.Count == 0 || _lightsFound is not { } count)
        {
            LightsFoundText.Visibility = Visibility.Collapsed;
            return;
        }
        LightsFoundText.Text = count switch
        {
            0 => "No lights found here. Try a higher sensitivity.",
            1 => "Found 1 light",
            _ => $"Found {count} lights",
        };
        LightsFoundText.Visibility = Visibility.Visible;
    }

    private void OnScalingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading)
        {
            var path = _library.ImagePath(_item);
            Preview.SetImage(path, SelectedScaling(), _monitorSize);
            _ = LoadWandImageAsync(path);
            ShowCamera(_camera.ToFit(), force: true);
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateRegionView();
    }

    private double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>Makes <paramref name="camera"/> the preview's view and updates everything that depends on it; does nothing if it hasn't changed, unless forced.</summary>
    private void ShowCamera(PreviewCamera camera, bool force = false)
    {
        if (!force && camera == _camera)
        {
            return;
        }
        _camera = camera;
        Preview.SetCamera(camera);
        ZoomText.Text = $"{camera.ZoomPercent} %";
        ZoomOutButton.IsEnabled = camera.CanZoomOut;
        ZoomInButton.IsEnabled = camera.CanZoomIn;
        FitButton.IsEnabled = camera.CanZoomOut;
        UpdateRegionView();
    }

    private void OnZoomOut(object sender, RoutedEventArgs e) => ShowCamera(_camera.StepOut());

    private void OnZoomIn(object sender, RoutedEventArgs e) => ShowCamera(_camera.StepIn());

    private void OnZoomFit(object sender, RoutedEventArgs e) => ShowCamera(_camera.ToFit());

    private void UpdateRegionView()
    {
        var pixels = Preview.PixelSize;
        RegionView? view = null;
        NormalizedRect? desktopVisible = null;
        if (pixels.Width >= 2 && pixels.Height >= 2 && _item.PixelWidth > 0 && _item.PixelHeight > 0)
        {
            // Where the whole image lands on the desktop-sized scene, then where the camera shows that.
            var imageBoundsOnRender = ScalingMath.ComputeScaledDestination(new System.Drawing.Size(_item.PixelWidth, _item.PixelHeight), _monitorSize, _renderSize, SelectedScaling());
            view = new RegionView(_camera.MapRect(imageBoundsOnRender), pixels, DpiScale);
            // The wand floods only what the desktop shows, however far the preview is zoomed in.
            desktopVisible = new RegionView(imageBoundsOnRender, _renderSize, 1).VisibleBounds;
        }
        if (view != _regionView)
        {
            // A stroke maps the pointer with the view it started in, so it can't carry on through a zoom, pan or resize.
            _wand.CancelStroke();
        }
        _regionView = view;
        _desktopVisible = desktopVisible;
        foreach (var editor in _editors.Values)
        {
            editor.SetView(view);
        }
    }

    private void OnRegionsChanged(EffectKind kind)
    {
        var editor = _editors[kind];
        var state = editor.State;
        Preview.SetRegions(kind, state);
        if (kind == _activeTab)
        {
            Preview.SetOverlay(editor.Overlay(), (float)DpiScale);
            SyncRegionControls();
        }
        if (state.Equals(RegionsOf(_item, kind)))
        {
            return;
        }
        _item = WithRegions(_item, kind, state);
        _saveTimer.Stop();
        _saveTimer.Start();
        if (kind == EffectKind.Lights)
        {
            UpdateLightsFound();
        }
        if (IsOnDesktop)
        {
            _liveRegions[kind].Post(state);
        }
    }

    private void SyncRegionControls()
    {
        var editor = ActiveEditor;
        var state = editor.State;
        _syncingRegions = true;
        InvertRegions.IsChecked = state.Invert;
        if (!_featherCommit.IsEnabled && Math.Abs(Feather.Value - state.FeatherPct) > 1e-9)
        {
            Feather.Value = state.FeatherPct;
        }
        _syncingRegions = false;
        FeatherValue.Text = $"{state.FeatherPct:0.0}%";
        AddRegionButton.IsEnabled = editor.CanAddRegion;
        DeleteRegionButton.IsEnabled = editor.SelectedRegion is not null;
        UndoButton.IsEnabled = editor.CanUndo;
        RedoButton.IsEnabled = editor.CanRedo;
    }

    private void OnPreviewPointer(object? sender, PreviewPointerEventArgs e)
    {
        var editor = ActiveEditor;
        switch (e.Action)
        {
            case PreviewPointerAction.Pressed:
                Focus();
                // In wand mode a press grabs, except on the selected region's corner or arrow handle, which still drags.
                if (_wand.IsOn && !editor.IsOverHandle(e.Position))
                {
                    _pointerOwner = PointerOwner.Wand;
                    if (_regionView is { } view && _desktopVisible is { } desktopVisible)
                    {
                        var modifiers = Keyboard.Modifiers;
                        _wand.BeginStroke(view, desktopVisible, e.Position,
                            isRemove: (modifiers & ModifierKeys.Alt) != 0,
                            isNewRegion: (modifiers & ModifierKeys.Shift) != 0);
                    }
                }
                else
                {
                    _pointerOwner = PointerOwner.Editor;
                    editor.PointerDown(e.Position);
                }
                break;
            case PreviewPointerAction.Moved:
                switch (_pointerOwner)
                {
                    case PointerOwner.Wand:
                        _wand.ExtendStroke(e.Position);
                        break;
                    case PointerOwner.Editor:
                        editor.PointerMove(e.Position);
                        break;
                    case PointerOwner.None:
                        // Hovering shows where a click would add a corner; in wand mode a click grabs instead.
                        if (!_wand.IsOn)
                        {
                            editor.PointerMove(e.Position);
                        }
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(e), _pointerOwner, "Unknown pointer owner.");
                }
                break;
            case PreviewPointerAction.Released:
                var owner = _pointerOwner;
                _pointerOwner = PointerOwner.None;
                if (owner == PointerOwner.Wand)
                {
                    ApplyWandStroke();
                }
                else
                {
                    editor.PointerUp();
                }
                break;
            case PreviewPointerAction.SecondaryClicked:
                editor.RemoveVertexAt(e.Position);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(e), e.Action, "Unknown pointer action.");
        }
    }

    /// <summary>
    /// Ends the wand stroke, applies it to the open tab's regions as one undo step and says what didn't fit or
    /// that nothing changed.
    /// </summary>
    private void ApplyWandStroke()
    {
        if (_wand.EndStroke(_activeTab == EffectKind.Wind) is not { } request)
        {
            return;
        }
        // A Soft edge change still waiting to commit is its own undo step, not part of the grab's.
        CommitFeather();
        var outcome = ActiveEditor.ApplyGrab(request);
        var lines = WandMessages.For(outcome, request.IsRemove);
        ShowWandStatus(lines.Count == 0 ? null : string.Join(Environment.NewLine, lines));
    }

    /// <summary>Shows a wand message in <see cref="StatusText"/>, or with null clears the last one if it is still showing.</summary>
    private void ShowWandStatus(string? message)
    {
        if (message is not null)
        {
            StatusText.Text = message;
            _wandStatus = message;
            return;
        }
        if (_wandStatus is not null && StatusText.Text == _wandStatus)
        {
            StatusText.Text = string.Empty;
        }
        _wandStatus = null;
    }

    /// <summary>
    /// Decodes the photo the wand reads on a worker thread. Does nothing if this photo is already loaded or loading;
    /// a result for a photo that is no longer the editor's is dropped. Any failure, running out of memory included,
    /// leaves the wand unavailable with "The magic wand couldn't read this photo." and is logged.
    /// </summary>
    private async Task LoadWandImageAsync(string path)
    {
        if (path == _wandImagePath)
        {
            return;
        }
        _wandDecode?.Cancel();
        _wandDecode?.Dispose();
        var decode = new CancellationTokenSource();
        var token = decode.Token;
        _wandDecode = decode;
        _wandImagePath = path;
        _wandPhoto = WandPhoto.Decoding;
        _wand.SetImage(null);
        SyncWandControls();
        try
        {
            var image = await Task.Run(() => DecodeWandImage(path, token), token);
            if (token.IsCancellationRequested || path != _wandImagePath)
            {
                return;
            }
            _wandPhoto = WandPhoto.Ready;
            _wand.SetImage(image);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            // Nothing awaits this task, so whatever went wrong, running out of memory for a huge photo included,
            // ends here rather than leaving the toggle on "Getting the photo ready…".
            if (token.IsCancellationRequested || path != _wandImagePath)
            {
                return;
            }
            Log.Error("editor", "event=wand-decode-failed", ex);
            _wandPhoto = WandPhoto.Failed;
            _wand.SetImage(null);
        }
        SyncWandControls();
    }

    /// <summary>Runs on a worker thread: the whole, uncropped photo at the wand's working size.</summary>
    private static WandImage DecodeWandImage(string path, CancellationToken token)
    {
        var source = WicImageLoader.ReadSize(path);
        var (width, height) = WandImage.WorkSize(source.Width, source.Height);
        token.ThrowIfCancellationRequested();
        var decoded = WicImageLoader.Load(path, new System.Drawing.Size(width, height));
        token.ThrowIfCancellationRequested();
        return WandImage.FromBgra(decoded.Pixels, decoded.Width, decoded.Height, decoded.Stride);
    }

    private void OnMagicWandClick(object sender, RoutedEventArgs e) => ToggleWand();

    private void ToggleWand()
    {
        _wand.Toggle();
        if (_wand.IsOn)
        {
            // Nothing can be edited while the outlines are hidden.
            ShowOutlines.IsChecked = true;
        }
        // The toggle checks itself when clicked; this puts it back if the wand didn't turn on.
        SyncWandControls();
    }

    private void OnWandToleranceChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _syncingWand)
        {
            return;
        }
        _wand.TolerancePct = Math.Round(WandTolerance.Value);
    }

    private void OnWandChanged()
    {
        if (_wand.IsOn && !_wasWandOn)
        {
            // Setting the view again drops the corner ghost the editor may be showing; a click in wand mode grabs instead.
            ActiveEditor.SetView(_regionView);
        }
        _wasWandOn = _wand.IsOn;
        if (_wandShown != (_wand.IsOn, _wand.IsAvailable, _wand.TolerancePct))
        {
            SyncWandControls();
        }
        UpdateWandTint();
    }

    /// <summary>Makes the toggle, the tolerance slider and the help text follow the wand, whatever turned it on or off.</summary>
    private void SyncWandControls()
    {
        _wandShown = (_wand.IsOn, _wand.IsAvailable, _wand.TolerancePct);
        var isGlass = ModeOf(_activeTab) == RegionEditMode.Plane;
        MagicWandToggle.Visibility = isGlass ? Visibility.Collapsed : Visibility.Visible;
        MagicWandToggle.IsEnabled = _wand.IsAvailable;
        MagicWandToggle.IsChecked = _wand.IsOn;
        MagicWandToggle.ToolTip = _wandPhoto switch
        {
            WandPhoto.Decoding => "Getting the photo ready…",
            WandPhoto.Failed => "The magic wand couldn't read this photo.",
            WandPhoto.Ready => "Magic wand (W)",
            _ => throw new ArgumentOutOfRangeException(nameof(_wandPhoto), _wandPhoto, "Unknown wand photo state."),
        };
        var wandVisibility = _wand.IsOn ? Visibility.Visible : Visibility.Collapsed;
        WandTolerancePanel.Visibility = wandVisibility;
        WandHelp.Visibility = wandVisibility;
        // A pane always has 4 corners, so corners can't be added or removed on the glass tab.
        CornerHelp.Visibility = isGlass || _wand.IsOn ? Visibility.Collapsed : Visibility.Visible;
        _syncingWand = true;
        if (Math.Abs(WandTolerance.Value - _wand.TolerancePct) > 1e-9)
        {
            WandTolerance.Value = _wand.TolerancePct;
        }
        _syncingWand = false;
        WandToleranceValue.Text = $"{Math.Round(_wand.TolerancePct)}";
    }

    /// <summary>
    /// Tints the stroke's grab in the preview. The render thread gets its own copy, since the wand grows the grab in place;
    /// a stroke's first grab is shown at once, then <see cref="_wandTintTimer"/> copies it at most once per frame, and only
    /// when it grew, until the stroke ends. Clearing is immediate; the outline the grab made replaces the tint.
    /// </summary>
    private void UpdateWandTint()
    {
        if (_wand.LiveGrab is null)
        {
            _wandTintTimer.Stop();
            _tintSource = null;
            if (_isTintShown)
            {
                _isTintShown = false;
                Preview.SetWandTint(null, false);
            }
            return;
        }
        if (!_wandTintTimer.IsEnabled)
        {
            PushWandTint();
            _wandTintTimer.Start();
        }
    }

    private void PushWandTint()
    {
        if (_wand.LiveGrab is not { } grab)
        {
            // The stroke ended without a Changed reaching here; nothing is left to tint.
            _wandTintTimer.Stop();
            return;
        }
        var isRemove = _wand.IsRemoving;
        if (_isTintShown && ReferenceEquals(grab, _tintSource) && grab.Count == _tintCount && isRemove == _tintIsRemove)
        {
            return;
        }
        _tintSource = grab;
        _tintCount = grab.Count;
        _tintIsRemove = isRemove;
        _isTintShown = true;
        Preview.SetWandTint(grab.Clone(), isRemove);
    }

    private void OnAddRegion(object sender, RoutedEventArgs e)
    {
        ShowOutlines.IsChecked = true;
        ActiveEditor.AddRegion();
    }

    private void OnDeleteRegion(object sender, RoutedEventArgs e) => ActiveEditor.DeleteSelectedRegion();

    private void OnInvertChanged(object sender, RoutedEventArgs e)
    {
        if (!_loading && !_syncingRegions)
        {
            ActiveEditor.SetInvert(InvertRegions.IsChecked == true);
        }
    }

    private void OnFeatherChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _syncingRegions)
        {
            return;
        }
        ActiveEditor.SetFeather(Math.Round(Feather.Value, 1), commit: false);
        _featherCommit.Stop();
        _featherCommit.Start();
    }

    /// <summary>Commits a pending soft-edge change, if there is one, to the open tab's regions.</summary>
    private void CommitFeather()
    {
        if (!_featherCommit.IsEnabled)
        {
            return;
        }
        _featherCommit.Stop();
        ActiveEditor.SetFeather(Math.Round(Feather.Value, 1), commit: true);
    }

    private void OnOutlinesChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        // Shared by all tabs, so every effect's editor follows it.
        var isShown = ShowOutlines.IsChecked == true;
        if (!isShown)
        {
            _wand.TurnOff();
        }
        foreach (var editor in _editors.Values)
        {
            editor.SetEnabled(isShown);
        }
    }

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        _wand.CancelStroke();
        _featherCommit.Stop();
        ActiveEditor.Undo();
    }

    private void OnRedo(object sender, RoutedEventArgs e)
    {
        _wand.CancelStroke();
        ActiveEditor.Redo();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Overlay.Visibility == Visibility.Visible)
        {
            return;
        }
        if (e.Key == Key.Space && Preview.IsUnderCursor())
        {
            // Space over the preview is for panning. A focused switch or button would otherwise take it, capture the
            // mouse so the preview never sees the drag, and click when Space comes up.
            Focus();
            _isSpaceSwallowed = true;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && !e.IsRepeat)
        {
            // A fresh Space press off the preview: any earlier swallowed press has ended, wherever its release went.
            _isSpaceSwallowed = false;
        }
        if (IsWandAlt(e))
        {
            // Alt is held to remove with the wand; WPF would otherwise take it as a menu key and pull focus away.
            e.Handled = true;
            return;
        }
        var modifiers = Keyboard.Modifiers;
        if (e.Key is Key.Delete or Key.Back && modifiers == ModifierKeys.None)
        {
            e.Handled = ActiveEditor.DeleteSelectedVertex();
        }
        else if (e.Key == Key.W && modifiers == ModifierKeys.None && !e.IsRepeat && Keyboard.FocusedElement is not TextBoxBase)
        {
            if (_wand.IsAvailable)
            {
                ToggleWand();
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Escape && modifiers == ModifierKeys.None && !IsDropDownOpen())
        {
            e.Handled = _wand.Escape(ActiveEditor);
        }
        else if (e.Key == Key.Z && modifiers == ModifierKeys.Control)
        {
            OnUndo(sender, e);
            e.Handled = true;
        }
        else if ((e.Key == Key.Y && modifiers == ModifierKeys.Control) || (e.Key == Key.Z && modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            OnRedo(sender, e);
            e.Handled = true;
        }
        else if (IsZoomShortcut(e.Key, modifiers) && ZoomFor(e.Key) is { } zoom)
        {
            ShowCamera(zoom);
            e.Handled = true;
        }
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _isSpaceSwallowed)
        {
            _isSpaceSwallowed = false;
            e.Handled = true;
        }
        else if (IsWandAlt(e))
        {
            // Releasing Alt on its own would open the window's menu mode.
            e.Handled = true;
        }
    }

    /// <summary>Whether the focus is in an open dropdown (such as Scaling's), which Esc closes first.</summary>
    private static bool IsDropDownOpen() => Keyboard.FocusedElement switch
    {
        ComboBox box => box.IsDropDownOpen,
        ComboBoxItem item => ItemsControl.ItemsControlFromItemContainer(item) is ComboBox { IsDropDownOpen: true },
        _ => false,
    };

    /// <summary>An Alt key on its own while the wand is on, where Alt means remove.</summary>
    private bool IsWandAlt(KeyEventArgs e) => _wand.IsOn && e.Key == Key.System && e.SystemKey is Key.LeftAlt or Key.RightAlt;

    /// <summary>Ctrl with a zoom key; Ctrl+Shift+= also counts, because that is how Ctrl++ is typed.</summary>
    private static bool IsZoomShortcut(Key key, ModifierKeys modifiers) =>
        modifiers == ModifierKeys.Control
        || (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key is Key.OemPlus or Key.Add);

    /// <summary>The camera a Ctrl+key zoom shortcut asks for, or null if the key isn't one.</summary>
    private PreviewCamera? ZoomFor(Key key) => key switch
    {
        Key.D0 or Key.NumPad0 => _camera.ToFit(),
        Key.D1 or Key.NumPad1 => _camera.ToActual(),
        Key.OemPlus or Key.Add => _camera.StepIn(),
        Key.OemMinus or Key.Subtract => _camera.StepOut(),
        _ => null,
    };

    private void OnPreviewAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var available = Math.Max(0, PreviewArea.ActualHeight - (ZoomBar.Height + ZoomBar.Margin.Top + ZoomBar.Margin.Bottom));
        var width = PreviewArea.ActualWidth;
        var height = width / _aspect;
        if (height > available)
        {
            height = available;
            width = height * _aspect;
        }
        Preview.Width = Math.Max(1, width - 2);
        Preview.Height = Math.Max(1, height - 2);
    }

    private void OnApply(object sender, RoutedEventArgs e)
    {
        Save();
        Preview.Visibility = Visibility.Hidden;
        Overlay.Visibility = Visibility.Visible;
        ApplyPanel.Open(_item, SelectedScaling(), async (selector, scaling) =>
        {
            var start = await _engine.EnsureRunningAsync(CancellationToken.None);
            if (start != EngineStart.Running)
            {
                return EngineConnection.Describe(start);
            }
            var response = await _engine.SendAsync(new ApplyWallpaper(_item.Id, selector, scaling), CancellationToken.None);
            if (response is Failed failed)
            {
                return failed.Message;
            }
            if (response is null)
            {
                return "The wallpaper engine didn't respond.";
            }
            await _window.RefreshEngineStatusAsync();
            StatusText.Text = "Applied. It's on your desktop now.";
            return null;
        });
    }

    private void OnBack(object sender, RoutedEventArgs e) => _window.ShowLibrary();

    private void Save()
    {
        _saveTimer.Stop();
        try
        {
            _library.Update(_item);
        }
        catch (InvalidOperationException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("app", "event=save-failed", ex);
            StatusText.Text = "Your changes couldn't be saved.";
        }
    }

    private void UpdateLabels()
    {
        SnowDensityValue.Text = Percent(SnowDensity);
        SnowSpeedValue.Text = Percent(SnowSpeed);
        SnowWindValue.Text = Percent(SnowWind);
        SnowSizeValue.Text = Percent(SnowFlakeSize);
        RainDensityValue.Text = Percent(RainDensity);
        RainSpeedValue.Text = Percent(RainSpeed);
        RainWindValue.Text = Percent(RainWind);
        RainLengthValue.Text = Percent(RainLength);
        RainBrightnessValue.Text = Percent(RainBrightness);
        GlassDropsValue.Text = Percent(GlassDrops);
        GlassDropSizeValue.Text = Percent(GlassDropSize);
        GlassSlidingValue.Text = Percent(GlassSliding);
        GlassFogValue.Text = Percent(GlassFog);
        WaterStretchValue.Text = Percent(WaterStretch);
        WaterFoamValue.Text = Percent(WaterFoam);
        WaterMistValue.Text = Percent(WaterMist);
        WindSwayValue.Text = Percent(WindSway);
        WindGustsValue.Text = Percent(WindGusts);
        WindFlutterValue.Text = Percent(WindFlutter);
        LightsHowOftenValue.Text = Percent(LightsHowOften);
        LightsIntensityValue.Text = Percent(LightsIntensity);
        LightsSensitivityValue.Text = Percent(LightsSensitivity);
        SparkleAmountValue.Text = Percent(SparkleAmount);
        SparkleBrightnessValue.Text = Percent(SparkleBrightness);
    }

    private static string Percent(Slider slider) => $"{Math.Round(slider.Value)}%";

    private void SelectScaling(WallpaperScaling scaling)
    {
        foreach (ComboBoxItem option in ScalingChoice.Items)
        {
            if ((string)option.Tag == scaling.ToString())
            {
                ScalingChoice.SelectedItem = option;
            }
        }
    }

    private WallpaperScaling SelectedScaling() =>
        Enum.TryParse<WallpaperScaling>((ScalingChoice.SelectedItem as ComboBoxItem)?.Tag as string, out var scaling) ? scaling : WallpaperScaling.Fill;

    /// <summary>The Regions panel's wording for one tab. <see cref="Invert"/> is null where the effect can't be inverted.</summary>
    private sealed record RegionCopy(string? Invert, string Add, string Delete, string Help)
    {
        public static RegionCopy For(EffectKind kind) => kind switch
        {
            EffectKind.Snow => new("Snow everywhere except the regions", "Add region", "Delete region",
                "Without regions, snow covers the whole picture. Add a region and drag its corners onto a window or the sky."),
            EffectKind.Rain => new("Rain everywhere except the regions", "Add region", "Delete region",
                "Without regions, rain covers the whole picture."),
            EffectKind.Glass => new(null, "Add pane", "Delete pane",
                "Without panes, the whole picture is the glass. Add a pane and drag its corners onto a window."),
            EffectKind.Water => new(null, "Add water region", "Delete region",
                "Add a region on a waterfall or river, then drag the arrow the way the water flows. A longer arrow flows faster."),
            EffectKind.Wind => new(null, "Add region", "Delete region",
                "Draw around a tree or grass, a little larger than it. Drag the arrow to set the wind's direction and strength."),
            EffectKind.Lights => new(null, "Add region", "Delete region",
                "Draw around the lights you want to twinkle."),
            EffectKind.Sparkle => new("Sparkle everywhere except the regions", "Add region", "Delete region",
                "Sparkle shows on bright snow. Leave it with no regions to sparkle everywhere, or draw where you want it."),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown effect."),
        };
    }
}
