namespace LiveWallpaper.Core.Regions.Wand;

/// <summary>
/// The magic wand's on/off state, tolerance and the click or brush stroke in progress. A completed stroke
/// comes out of <see cref="EndStroke"/> as a <see cref="WandGrabRequest"/> for <see cref="RegionEditor.ApplyGrab"/>.
/// Pointer positions are in view pixels, as in <see cref="RegionEditor"/>.
/// </summary>
public sealed class WandTool
{
    /// <summary>The tolerance the slider starts at each time the editor opens (it is not saved).</summary>
    public const double DefaultTolerancePct = 30;

    private const double MaxTolerancePct = 100;
    private const double WindMarginFraction = 0.01;

    private WandImage? _image;
    private RegionEditMode _mode = RegionEditMode.Free;
    private bool _isOn;
    private double _tolerancePct = DefaultTolerancePct;
    private ActiveStroke? _stroke;

    /// <summary>Raised after <see cref="IsOn"/>, <see cref="IsAvailable"/>, <see cref="LiveGrab"/>, <see cref="IsRemoving"/> or <see cref="TolerancePct"/> changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Whether wand mode is on: a left press grabs instead of starting a drag.</summary>
    public bool IsOn => _isOn;

    /// <summary>Whether the wand can be turned on: the photo is decoded and the tab is not glass (<see cref="RegionEditMode.Plane"/>).</summary>
    public bool IsAvailable => _image is not null && _mode != RegionEditMode.Plane;

    /// <summary>The tolerance slider, 0-100; values outside are clamped and NaN is ignored. Applies from the next stroke.</summary>
    public double TolerancePct
    {
        get => _tolerancePct;
        set
        {
            if (double.IsNaN(value))
            {
                return;
            }
            Update(() => _tolerancePct = Math.Clamp(value, 0, MaxTolerancePct));
        }
    }

    /// <summary>The pixels the stroke in progress has grabbed, for the live tint; null when no stroke is in progress.</summary>
    public PixelMask? LiveGrab => _stroke?.Stroke.Grab;

    /// <summary>Whether the stroke in progress removes (Alt) rather than adds.</summary>
    public bool IsRemoving => _stroke?.IsRemove ?? false;

    /// <summary>
    /// Sets the decoded photo the wand reads, or null while it is not ready or could not be read (which also
    /// turns the wand off). Always cancels a stroke in progress: its pixels belong to the previous photo.
    /// </summary>
    public void SetImage(WandImage? image) => Update(() =>
    {
        _image = image;
        _stroke = null;
        if (image is null)
        {
            _isOn = false;
        }
    });

    /// <summary>Sets the tab's editing mode. Glass (<see cref="RegionEditMode.Plane"/>) has no wand, so it turns the wand off.</summary>
    public void SetMode(RegionEditMode mode) => Update(() =>
    {
        _mode = mode;
        if (mode == RegionEditMode.Plane)
        {
            _isOn = false;
            _stroke = null;
        }
    });

    /// <summary>Turns the wand on or off (W); does nothing while it is unavailable.</summary>
    public void Toggle()
    {
        if (!IsAvailable)
        {
            return;
        }
        Update(() =>
        {
            _isOn = !_isOn;
            if (!_isOn)
            {
                _stroke = null;
            }
        });
    }

    /// <summary>Turns the wand off and cancels a stroke in progress (tab switch, outlines hidden).</summary>
    public void TurnOff() => Update(() =>
    {
        _isOn = false;
        _stroke = null;
    });

    /// <summary>
    /// Esc: clears the editor's selection if there is one, else turns the wand off if it is on.
    /// Returns false when there was nothing to do, so the key can go elsewhere.
    /// </summary>
    public bool Escape(RegionEditor editor)
    {
        if (editor.SelectedRegion is not null)
        {
            editor.ClearSelection();
            return true;
        }
        if (_isOn)
        {
            TurnOff();
            return true;
        }
        return false;
    }

    /// <summary>Drops the stroke in progress without applying it.</summary>
    public void CancelStroke() => Update(() => _stroke = null);

    /// <summary>
    /// Starts a click or brush stroke at a screen point and floods from it. Does nothing unless the wand is on and
    /// available, or when the press is outside the part of the photo the desktop shows (such as on the bars beside
    /// the photo). Later samples of the stroke that go past the photo's edge are moved onto its edge pixel.
    /// </summary>
    /// <param name="view">How the image is shown, for mapping this and later pointer positions onto it.</param>
    /// <param name="desktopVisible">The part of the photo visible on the desktop, in image coordinates: floods stay inside it.</param>
    /// <param name="screen">The press position in view pixels.</param>
    /// <param name="isRemove">True when the stroke removes from regions (Alt).</param>
    /// <param name="isNewRegion">True when an adding stroke always becomes new regions (Shift).</param>
    public void BeginStroke(RegionView view, NormalizedRect desktopVisible, RegionPoint screen, bool isRemove, bool isNewRegion)
    {
        if (!_isOn || !IsAvailable || _image is not { } image)
        {
            return;
        }
        var limit = PixelRect.From(desktopVisible, image.Width, image.Height);
        var startImage = view.ToImage(screen);
        if (!IsInside(startImage, limit, image))
        {
            return;
        }
        Update(() =>
        {
            var stroke = new WandStroke(image, WandGrab.ThresholdFor(_tolerancePct), limit);
            _stroke = new ActiveStroke(image, stroke, view, startImage, limit, isRemove, isNewRegion) { LastScreen = screen };
            _stroke.Sample(startImage);
        });
    }

    /// <summary>Continues the stroke to a screen point, flooding every 4 screen pixels along the way.</summary>
    public void ExtendStroke(RegionPoint screen)
    {
        if (_stroke is not { } active)
        {
            return;
        }
        var before = active.Stroke.Grab.Count;
        foreach (var point in WandStroke.SamplePath(active.LastScreen, screen))
        {
            active.Sample(active.View.ToImage(point));
        }
        active.LastScreen = screen;
        if (active.Stroke.Grab.Count != before)
        {
            Raise();
        }
    }

    /// <summary>
    /// Ends the stroke and returns it for <see cref="RegionEditor.ApplyGrab"/>, or null when no stroke is in progress.
    /// On the wind tab an adding stroke is grown by 1 % of the image height.
    /// </summary>
    public WandGrabRequest? EndStroke(bool isWindTab)
    {
        if (_stroke is not { } active)
        {
            return null;
        }
        var growPx = isWindTab && !active.IsRemove
            ? (int)Math.Round(WindMarginFraction * active.Image.Height, MidpointRounding.AwayFromZero)
            : 0;
        var request = new WandGrabRequest(active.Stroke.Grab, active.StartImage, active.IsRemove, active.IsNewRegion, growPx, active.Limit);
        Update(() => _stroke = null);
        return request;
    }

    // Whether the normalized image point lies on a work pixel inside the limit, without clamping onto the image.
    private static bool IsInside(RegionPoint imagePoint, PixelRect limit, WandImage image)
    {
        var x = Math.Floor(imagePoint.X * image.Width);
        var y = Math.Floor(imagePoint.Y * image.Height);
        // NaN fails every comparison, so it is outside.
        return x >= Math.Max(0, limit.Left) && x < Math.Min(image.Width, limit.Right)
            && y >= Math.Max(0, limit.Top) && y < Math.Min(image.Height, limit.Bottom);
    }

    // Applies a change and raises Changed once if anything observable changed.
    private void Update(Action change)
    {
        var before = (_isOn, IsAvailable, LiveGrab, IsRemoving, _tolerancePct);
        change();
        if (before != (_isOn, IsAvailable, LiveGrab, IsRemoving, _tolerancePct))
        {
            Raise();
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    private sealed class ActiveStroke(
        WandImage image, WandStroke stroke, RegionView view, RegionPoint startImage, PixelRect limit, bool isRemove, bool isNewRegion)
    {
        public WandImage Image { get; } = image;

        public WandStroke Stroke { get; } = stroke;

        public RegionView View { get; } = view;

        public RegionPoint StartImage { get; } = startImage;

        public PixelRect Limit { get; } = limit;

        public bool IsRemove { get; } = isRemove;

        public bool IsNewRegion { get; } = isNewRegion;

        public RegionPoint LastScreen { get; set; }

        // Floods from the work pixel containing a normalized image point, clamped onto the image.
        public void Sample(RegionPoint imagePoint) => Stroke.AddSample(
            PixelIndex(imagePoint.X, Image.Width),
            PixelIndex(imagePoint.Y, Image.Height));

        private static int PixelIndex(double normalized, int size) =>
            double.IsNaN(normalized) ? 0 : (int)Math.Clamp(Math.Floor(normalized * size), 0, size - 1);
    }
}
