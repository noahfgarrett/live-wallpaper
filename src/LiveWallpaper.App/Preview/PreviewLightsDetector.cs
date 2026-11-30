using System.Diagnostics;
using System.Drawing;
using LiveWallpaper.Core.Diagnostics;
using LiveWallpaper.Core.Lights;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Media;

namespace LiveWallpaper.App.Preview;

/// <summary>
/// Finds the preview's bulbs: the whole, uncropped photo decoded at <see cref="LightFinder.DetectionSize"/> (as the engine
/// does), on a worker thread, again (debounced) when the image, the Lights regions or Sensitivity change. The render
/// thread reads <see cref="Latest"/>; the previous bulbs stay until a newer list is ready, and a failed decode keeps them.
/// </summary>
internal sealed class PreviewLightsDetector : IDisposable
{
    /// <summary>Shorter than the engine's, so the preview answers a Sensitivity drag quickly.</summary>
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(150);

    private readonly Lock _gate = new();
    private readonly DetectionScheduler<LightsDetection, LightList?> _scheduler;
    private LightList _latest = LightList.Empty;
    private string? _imagePath;
    private LightsSettings _settings = new();
    private RegionSet _regions = RegionSet.Empty;
    private LightsDetection? _requested;

    /// <param name="onFound">Called on the worker with the bulb count each time a new list is published.</param>
    public PreviewLightsDetector(Action<int> onFound)
    {
        ArgumentNullException.ThrowIfNull(onFound);
        _scheduler = new DetectionScheduler<LightsDetection, LightList?>(Debounce, Detect, list => Publish(list, onFound), TimeProvider.System);
    }

    /// <summary>The bulbs to draw. Safe from any thread.</summary>
    public LightList Latest => Volatile.Read(ref _latest);

    public void SetImage(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        lock (_gate)
        {
            _imagePath = path;
            Refresh();
        }
    }

    public void Apply(LightsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            _settings = settings;
            Refresh();
        }
    }

    public void SetRegions(RegionSet regions)
    {
        ArgumentNullException.ThrowIfNull(regions);
        lock (_gate)
        {
            _regions = regions;
            Refresh();
        }
    }

    public void Dispose() => _scheduler.Dispose();

    /// <summary>
    /// Asks for a detection when Lights is on, the image is known, and the image, regions or Sensitivity differ from the
    /// last one asked for. Other settings never re-detect. Callers hold <see cref="_gate"/>.
    /// </summary>
    private void Refresh()
    {
        if (!_settings.Enabled || _imagePath is null)
        {
            return;
        }
        var next = new LightsDetection(_imagePath, _regions, _settings.SensitivityPct);
        if (next.Equals(_requested))
        {
            return;
        }
        var isFirst = _requested is null;
        _requested = next;
        if (isFirst && _regions.Regions.Count == 0)
        {
            // Nothing was ever published, so there are no bulbs to clear: no run needed.
            return;
        }
        _scheduler.Request(next);
    }

    /// <summary>Runs on a worker thread. Returns null when the photo couldn't be read, so the previous bulbs stay.</summary>
    private static LightList? Detect(LightsDetection request, CancellationToken token)
    {
        if (request.Regions.Regions.Count == 0)
        {
            return LightList.Empty;
        }
        try
        {
            var started = Stopwatch.GetTimestamp();
            var source = WicImageLoader.ReadSize(request.ImagePath);
            var (width, height) = LightFinder.DetectionSize(source.Width, source.Height);
            token.ThrowIfCancellationRequested();
            var image = WicImageLoader.Load(request.ImagePath, new Size(width, height));
            token.ThrowIfCancellationRequested();
            // The decoded pixels live only for this call; nothing keeps a reference once it returns.
            var list = LightFinder.Find(image.Pixels, image.Width, image.Height, image.Stride, request.Regions, request.SensitivityPct);
            Log.Info("preview", $"event=lights-detected bulbs={list.Bulbs.Count} decoded={image.Width}x{image.Height} sensitivity={request.SensitivityPct} ms={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}");
            return list;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            Log.Error("preview", "event=lights-detect-failed action=keep-previous", ex);
            return null;
        }
    }

    private void Publish(LightList? list, Action<int> onFound)
    {
        if (list is null)
        {
            return;
        }
        Volatile.Write(ref _latest, list);
        onFound(list.Bulbs.Count);
    }

    private sealed record LightsDetection(string ImagePath, RegionSet Regions, double SensitivityPct);
}
