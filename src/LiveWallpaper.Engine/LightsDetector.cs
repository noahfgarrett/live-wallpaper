using System.Diagnostics;
using System.Drawing;
using LiveWallpaper.Core.Diagnostics;
using LiveWallpaper.Core.Lights;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Media;
using LiveWallpaper.Rendering;

namespace LiveWallpaper.Engine;

/// <summary>
/// Keeps one library item's bulbs current on every monitor showing it. Detection runs on the whole, uncropped photo,
/// decoded at <see cref="LightFinder.DetectionSize"/> on a worker thread, again (debounced) when the Lights regions or Sensitivity change.
/// The previous bulbs stay until a newer list is ready; a failed decode keeps them.
/// </summary>
/// <remarks>Apply, SetRegions and Dispose are called on the engine's UI thread only.</remarks>
internal sealed class LightsDetector : IDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private readonly Guid _itemId;
    private readonly string _imagePath;
    private readonly DetectionScheduler<LightsDetection, LightList?> _scheduler;
    private LightsSettings _settings;
    private RegionSet _regions;
    private LightsDetection? _requested;

    /// <param name="itemId">The library item, for the log.</param>
    /// <param name="imagePath">The item's source image file.</param>
    /// <param name="lights">The item's Lights settings and regions as the wallpapers were built.</param>
    /// <param name="targets">The Lights effect of every monitor showing the item.</param>
    /// <param name="onPublished">Called on the worker after a new list is set, so the render loop can wake.</param>
    /// <param name="time">The clock for the debounce.</param>
    public LightsDetector(Guid itemId, string imagePath, LightsSlot lights, IReadOnlyList<LightsEffect> targets, Action onPublished, TimeProvider time)
    {
        LightsEffect[] effects = [.. targets];
        _itemId = itemId;
        _imagePath = imagePath;
        _settings = lights.Settings;
        _regions = lights.Regions;
        _scheduler = new DetectionScheduler<LightsDetection, LightList?>(Debounce, Detect, list => Publish(list, effects, onPublished), time);
        Refresh();
    }

    public void Apply(LightsSettings settings)
    {
        _settings = settings;
        Refresh();
    }

    public void SetRegions(RegionSet regions)
    {
        _regions = regions;
        Refresh();
    }

    public void Dispose() => _scheduler.Dispose();

    /// <summary>Asks for a detection when Lights is on and the regions or Sensitivity differ from the last one asked for. Other settings never re-detect.</summary>
    private void Refresh()
    {
        if (!_settings.Enabled)
        {
            return;
        }
        var next = new LightsDetection(_itemId, _imagePath, _regions, _settings.SensitivityPct);
        if (next.Equals(_requested))
        {
            return;
        }
        var isFirst = _requested is null;
        _requested = next;
        if (isFirst && _regions.Regions.Count == 0)
        {
            // Nothing was ever published, so the effects already hold no bulbs: no run needed.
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
            Log.Info("engine", $"event=lights-detected item={request.ItemId} bulbs={list.Bulbs.Count} decoded={image.Width}x{image.Height} sensitivity={request.SensitivityPct} ms={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}");
            return list;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            Log.Error("engine", $"event=lights-detect-failed item={request.ItemId} action=keep-previous", ex);
            return null;
        }
    }

    private static void Publish(LightList? list, LightsEffect[] effects, Action onPublished)
    {
        if (list is null)
        {
            return;
        }
        foreach (var effect in effects)
        {
            effect.SetLights(list);
        }
        onPublished();
    }

    private sealed record LightsDetection(Guid ItemId, string ImagePath, RegionSet Regions, double SensitivityPct);
}
